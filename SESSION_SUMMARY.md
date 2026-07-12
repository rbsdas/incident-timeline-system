# Implementation Handoff — Feature 10: LLM Integration (`IIncidentAIService`, `AIResult`)

**Status: planning complete, approved, not yet started. No code has been written.**

---

## 1. Final agreed plan

Implement Feature 10 from `docs/mvp-sequencing.md`: wire a real Anthropic-backed
implementation behind the existing `IIncidentAIService` placeholder interface,
define the concrete `AIResult` type the locked API schema
(`docs/design_document.md` §8, `docs/dev_notes.md` items D/F/G/H) already
promises, and surface it as the incident document's `ai` field — replacing the
currently hardcoded `ai: null` in every reconstruct response.

**Scope for this pass:**
- `IIncidentAIService.AnalyzeAsync` stays `(SanitizedTimeline, CancellationToken)`
  — **no** `context`/`ReferenceIncident` parameter. That's Feature 10b
  (`IIncidentContextRetriever`), a separate future feature.
- `AnalyzeAsync` only ever produces **confident** or **unavailable** mode.
  Humble mode (the dual-mode gate's threshold logic — 1+ deploy event, 15+
  events, 2+ sources, 30-min window, evaluated in .NET **before** any LLM
  call) is Feature 11's job; Feature 11 will later decide whether to call
  `AnalyzeAsync` at all. `AIResult` still models all three modes as a type
  now, since the wire schema is already locked.
- The call site is wired into `ReconstructionService.ReconstructAsync` **now**,
  not deferred. Every reconstruct call will unconditionally attempt a real
  Anthropic API call until Feature 11 adds the gate on top of this — a
  deliberate, temporary cost/latency tradeoff (see §6, Risks).
- Model: **`claude-sonnet-5`** — this project's locked decision
  (`design_document.md` §9), not the generically-recommended Opus default.

---

## 2. Architecture decisions (locked — see §7 "Do not revisit")

1. **Dependency graph:** `IncidentTimeline.Sanitization.csproj` gains a new
   `ProjectReference` to `IncidentTimeline.Core.csproj` (Sanitization was
   previously a dependency-free leaf, same as Core). `AIResult` lives in
   `IncidentTimeline.Core/Models/`, not `Sanitization/Models/`, because
   `Incident.cs` (in `Core.Models`) must reference it, and `Core` — the
   shared kernel every pipeline stage depends on — must stay dependency-free
   itself. This is now documented as a permanent convention in `CLAUDE.md` →
   Key Interfaces → `IIncidentAIService`.
2. **`AIMode` is a real C# enum**, a deliberate exception to this repo's
   usual plain-validated-string convention (`source`/`type` are strings).
   Justified because Feature 11's gate constructs this value in code.
   Requires **both**:
   - `[BsonRepresentation(BsonType.String)]` on the `Mode` property (Mongo
     driver defaults enums to int storage otherwise).
   - `[JsonConverter(typeof(JsonStringEnumConverter<AIMode>))]` on the enum
     declaration (so API responses serialize `"mode": "confident"`, not
     `"mode": 0`).
   Now documented as a permanent convention in `CLAUDE.md`.
3. **Testability seam:** the Anthropic SDK's `AnthropicClient`/
   `client.Messages.Create` has no interface or virtual members, so the
   single SDK call is wrapped behind a project-owned `IAnthropicMessagesClient`
   interface. `AnthropicIncidentAIService` (the real logic — prompt building,
   event cap, response parsing, error handling) depends only on that
   interface and is fully mockable. The thin `AnthropicMessagesClient`
   adapter itself is deliberately **not** unit tested (no branching logic) —
   verified via one manual smoke test against the real API before merge.
   Now documented as a permanent testing convention in `CLAUDE.md`.
4. **Secrets:** the Anthropic API key is never placed in `appsettings.json`.
   Development: `dotnet user-secrets`. Other environments: `Anthropic__ApiKey`
   env var (matches the existing `MongoConnector__*` convention). Now a
   permanent convention in `CLAUDE.md`'s Locked Decisions table.
5. **Read/write split:** only the reconstruct (write) path calls
   `AnalyzeAsync`. `GetIncidentAsync` (read path) surfaces the
   already-persisted `Incident.Ai` value and never re-invokes the AI service.
   Now a permanent contract in `CLAUDE.md`.
6. **`AnalyzeAsync` never throws.** On any failure (timeout, API error, rate
   limit, malformed structured-output JSON), it catches the exception, logs
   a warning, and returns `AIResult { Mode = Unavailable, Reason = ... }`.
   Reconstruction must never fail because the AI call failed.
7. **Event cap is implemented now, not deferred.** `AnthropicSettings.MaxEventsForAnalysis`
   (default 500) caps the events sent to the model, prioritizing anomalous
   events first; the dropped count is reported as `AIResult.TruncatedEventCount`.
   Small scope (~10 lines) — closes the one remaining gap in
   `design_document.md` §9 that had no code or doc example.

---

## 3. Implementation steps in order

1. Add `ProjectReference` from `IncidentTimeline.Sanitization.csproj` to
   `IncidentTimeline.Core.csproj`.
2. Create `src/IncidentTimeline.Core/Models/AIResult.cs` — `AIMode` enum,
   `AIResult`, `RootCauseHypothesis`, `TriggerEventRef` (exact shape in §4
   below).
3. Update `src/IncidentTimeline.Sanitization/Services/IIncidentAIService.cs`
   — return type `Task<object?>` → `Task<AIResult>`.
4. Create `IAnthropicMessagesClient` + `AnthropicMessagesClient` in
   `src/IncidentTimeline.Sanitization/Services/` — verify exact Anthropic C#
   SDK type names against the installed NuGet package version (the plan's
   SDK usage is based on skill-cached reference docs, not a live compile —
   expect to iterate against compiler errors here).
5. Create `AnthropicIncidentAIService` in the same folder — prompt building,
   event cap, structured-output parsing, exception → unavailable mapping.
6. Create `src/IncidentTimeline.Sanitization/Configuration/AnthropicSettings.cs`;
   add an `"Anthropic"` section to `appsettings.json` (no `ApiKey`); add
   `<UserSecretsId>` to `IncidentTimeline.Api.csproj`; set the dev secret
   locally via `dotnet user-secrets`.
7. Register everything in `src/IncidentTimeline.Api/Program.cs` (new
   `// AI (Anthropic)` grouped section).
8. Update `Incident.cs` (`Ai` type), `ReconstructionService.cs` (constructor
   + call site), `ReconstructResponse.cs` (`Ai` property).
9. Write/update all tests (§5 below).
10. Update all three docs — `docs/dev_notes.md`, `docs/design_document.md`,
    `docs/api-spec.md` (§6 below).
11. `dotnet build` (verify no cyclic reference errors from the new
    `Sanitization → Core` reference) and `dotnet test`.
12. Manual smoke test: real API key via user-secrets, POST
    `/incidents/reconstruct` against the seed dataset, confirm `ai` is a
    real confident-mode object; then simulate a failure path (bad key/model
    string) and confirm graceful `unavailable`-mode degradation without
    breaking reconstruction.
13. Confirm `GET /incidents/{id}` returns the persisted `ai` without
    re-invoking the LLM.

---

## 4. Exact shapes (for implementation reference)

**`src/IncidentTimeline.Core/Models/AIResult.cs`** (new):
```csharp
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System.Text.Json.Serialization;

namespace IncidentTimeline.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter<AIMode>))]
public enum AIMode { Confident, Humble, Unavailable }

public class AIResult
{
    [BsonElement("mode")]
    [BsonRepresentation(BsonType.String)]
    public AIMode Mode { get; set; }

    // Confident mode
    [BsonElement("summary")] [BsonIgnoreIfNull] public string? Summary { get; set; }
    [BsonElement("rootCauseHypotheses")] [BsonIgnoreIfNull] public List<RootCauseHypothesis>? RootCauseHypotheses { get; set; }
    [BsonElement("truncatedEventCount")] [BsonIgnoreIfNull] public int? TruncatedEventCount { get; set; }

    // Humble + unavailable mode (Reason shared by both)
    [BsonElement("reason")] [BsonIgnoreIfNull] public string? Reason { get; set; }
    [BsonElement("missingSignal")] [BsonIgnoreIfNull] public string? MissingSignal { get; set; }
    [BsonElement("mostAnomalousEvent")] [BsonIgnoreIfNull] public TriggerEventRef? MostAnomalousEvent { get; set; }
}

public class RootCauseHypothesis
{
    [BsonElement("rank")] public int Rank { get; set; }
    [BsonElement("confidence")] public string Confidence { get; set; } = "";
    [BsonElement("description")] public string Description { get; set; } = "";
    [BsonElement("triggerEvent")] public TriggerEventRef TriggerEvent { get; set; } = new();
}

public class TriggerEventRef
{
    [BsonElement("eventId")] [BsonIgnoreIfNull] public string? EventId { get; set; }
    [BsonElement("timestamp")] public DateTime Timestamp { get; set; }
    [BsonElement("service")] public string Service { get; set; } = "";
    [BsonElement("type")] public string Type { get; set; } = "";
}
```

**`IIncidentAIService.cs`:**
```csharp
public interface IIncidentAIService
{
    Task<AIResult> AnalyzeAsync(SanitizedTimeline timeline, CancellationToken cancellationToken = default);
}
```

**`IAnthropicMessagesClient.cs`** (new seam):
```csharp
public interface IAnthropicMessagesClient
{
    Task<string> CreateStructuredJsonAsync(
        string systemPrompt, string userPrompt, string jsonSchema,
        string model, int maxTokens, TimeSpan timeout,
        CancellationToken cancellationToken);
}
```
`AnthropicMessagesClient` implements this by calling
`client.Messages.Create(new MessageCreateParams { Model = model, ... })`
with `output_config.format` (structured outputs), model passed as a **raw
string** (`"claude-sonnet-5"`), returning the first text block's raw JSON.

**`AnthropicSettings.cs`** (new):
```csharp
public class AnthropicSettings
{
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "claude-sonnet-5";
    public int TimeoutSeconds { get; set; } = 30;
    public int MaxOutputTokens { get; set; } = 4096;
    public int MaxEventsForAnalysis { get; set; } = 500;
}
```

**`Program.cs`** — new `// AI (Anthropic)` section after `// Sanitization`:
```csharp
builder.Services.Configure<AnthropicSettings>(builder.Configuration.GetSection("Anthropic"));
builder.Services.AddSingleton(sp =>
{
    var settings = sp.GetRequiredService<IOptions<AnthropicSettings>>().Value;
    return new AnthropicClient { ApiKey = settings.ApiKey };
});
builder.Services.AddSingleton<IAnthropicMessagesClient, AnthropicMessagesClient>();
builder.Services.AddSingleton<IIncidentAIService, AnthropicIncidentAIService>();
```

**`Incident.cs`** line 48: `object? Ai` → `AIResult? Ai`, comment updated to
`// null = AI layer never invoked; { mode: "unavailable" } = invoked but failed`.

**`ReconstructionService.cs`** — constructor gains `IIncidentAIService aiService`
(4th primary-constructor param). `ReconstructAsync`'s commented-out lines
(48-51) become:
```csharp
var sanitized = sanitizationService.Sanitize(reconstructed);
// Unconditional confident-mode attempt on every reconstruct — Feature 11's
// dual-mode gate will later decide whether to call this at all. Never throws;
// failures surface as AIResult.Mode == Unavailable.
var aiResult = await aiService.AnalyzeAsync(sanitized, cancellationToken);
```
`Ai = aiResult` set on both the persisted `Incident` and the returned
`ReconstructResponse`. `GetIncidentAsync` sets `Ai = incident.Ai` (persisted
value) without calling `AnalyzeAsync`.

**`ReconstructResponse.cs`** — `public object? Ai => null;` (hardcoded
computed property) → `public AIResult? Ai { get; set; }` (real settable
property), `using IncidentTimeline.Core.Models;` added.

---

## 5. Files expected to change

**New files:**
- `src/IncidentTimeline.Core/Models/AIResult.cs`
- `src/IncidentTimeline.Sanitization/Services/IAnthropicMessagesClient.cs`
- `src/IncidentTimeline.Sanitization/Services/AnthropicMessagesClient.cs`
- `src/IncidentTimeline.Sanitization/Services/AnthropicIncidentAIService.cs`
- `src/IncidentTimeline.Sanitization/Configuration/AnthropicSettings.cs`
- `tests/IncidentTimeline.Sanitization.Tests/AnthropicIncidentAIServiceTests.cs`

**Modified files:**
- `src/IncidentTimeline.Sanitization/IncidentTimeline.Sanitization.csproj` (new `ProjectReference` to `Core`)
- `src/IncidentTimeline.Sanitization/Services/IIncidentAIService.cs` (return type)
- `src/IncidentTimeline.Core/Models/Incident.cs` (line 48: `Ai` type)
- `src/IncidentTimeline.Reconstruction/Services/ReconstructionService.cs` (constructor + call site)
- `src/IncidentTimeline.Reconstruction/Dtos/ReconstructResponse.cs` (`Ai` property)
- `src/IncidentTimeline.Api/Program.cs` (DI registration)
- `src/IncidentTimeline.Api/appsettings.json` (new `"Anthropic"` section, no `ApiKey`)
- `src/IncidentTimeline.Api/IncidentTimeline.Api.csproj` (add `<UserSecretsId>`)
- `tests/IncidentTimeline.Sanitization.Tests/IncidentTimeline.Sanitization.Tests.csproj` (add Moq, `ProjectReference` to `Core`)
- `tests/IncidentTimeline.Sanitization.Tests/DiRegistrationTests.cs` (extend with `IIncidentAIService` cases)
- `tests/IncidentTimeline.Reconstruction.Tests/ReconstructionServiceTests.cs` (constructor signature break + new test cases)
- `docs/dev_notes.md`, `docs/design_document.md`, `docs/api-spec.md`

**Test coverage to add:**
- `DiRegistrationTests.cs`: `IIncidentAIService_ResolvesAsAnthropicIncidentAIService`,
  `..._ResolvedViaSingleton_ReturnsSameInstance` (mock `IAnthropicMessagesClient`,
  `Options.Create(new AnthropicSettings())`).
- `AnthropicIncidentAIServiceTests.cs`: successful structured response →
  confident mode; malformed JSON → unavailable mode, no exception; client
  throws → unavailable mode, no exception; timeline exceeding
  `MaxEventsForAnalysis` → capped, `TruncatedEventCount` set; `AIResult`
  JSON round-trip confirms `mode` serializes as a lowercase string.
- `ReconstructionServiceTests.cs`: constructor call site needs a 4th mock
  `Mock<IIncidentAIService>` (breaking change — confirmed via grep this is
  the only direct-construction site). New cases: `ReconstructAsync`
  populates `Incident.Ai`/`ReconstructResponse.Ai` from the AI service
  result and it's what's passed to `UpsertAsync`; AI service returning
  unavailable mode still persists the incident; `GetIncidentAsync` does
  **not** re-invoke `IIncidentAIService` (`Times.Never()`).
- `IncidentTimeline.Api.Tests`: confirm `IncidentsControllerTests.cs` mocks
  `IReconstructionService`/`IPullReconstructionService` (not
  `ReconstructionService` concretely) — if so, no changes needed there.

**Documentation updates (all three docs, per `CLAUDE.md`'s Documentation Scope Rule):**
- `docs/dev_notes.md`: mark Feature 10 done in `mvp-sequencing.md`'s work
  table; note the `eventId` drift is fixed; note the `AnthropicSettings`
  secrets approach; add a tracking note that every reconstruct makes a real
  Anthropic API call with no gate until Feature 11 lands.
- `docs/design_document.md` §8: fix the confident-mode example to include
  `"eventId": "evt-001"` on `triggerEvent`; add a `truncatedEventCount`
  example; add a new humble-mode JSON example (currently undocumented
  anywhere):
  ```json
  "ai": {
    "mode": "humble",
    "reason": "Signal quality below the confident-mode threshold: only 1 source, 8 events (minimum 15).",
    "missingSignal": "No deployment event in window; fewer than the required 2 sources.",
    "mostAnomalousEvent": { "eventId": "evt-004", "timestamp": "2024-03-15T14:03:22Z", "service": "payment-api", "type": "error" }
  }
  ```
  §4: footnote the `IIncidentContextRetriever` call-sequence example
  (which shows a `context` param) to clarify Feature 10 ships
  `AnalyzeAsync(sanitized, ct)` — no context param — until 10b lands.
- `docs/api-spec.md`: same `eventId` fix; add the humble-mode example;
  update the `ai` field description (no longer "always null at POC" for
  newly-reconstructed incidents) and the reconstruct-behavior note.

---

## 6. Assumptions and constraints

- .NET 10 / C# (verified via `.csproj` — `<TargetFramework>net10.0</TargetFramework>`).
- Anthropic C# SDK: `AnthropicClient`, `client.Messages.Create(new MessageCreateParams
  { Model, MaxTokens, Messages, OutputConfig })`. No typed `Model.ClaudeSonnet5`
  constant confirmed to exist in the installed SDK version — plan uses raw
  string `"claude-sonnet-5"` (implicit string conversion). **Not verified by
  a live compile** — expect to iterate against compiler errors during step 4.
- Structured outputs via `OutputConfig.Format = new JsonOutputFormat { Schema = ... }`
  — the mechanism `design_document.md` §9 specifies ("Use `output_config.format`...
  to enforce the `ai` response schema directly rather than parsing free text").
- Mongo driver uses convention-based class mapping throughout this repo (no
  `BsonClassMap.RegisterClassMap` calls exist) — nested POCOs need no extra
  registration beyond `AIMode`'s explicit `BsonRepresentation` attribute.
- Unit tests must mock all Anthropic network interaction — no real API calls
  in the test suite (same rule as MongoDB tests using interfaces).
- This repo uses PowerShell (`Invoke-RestMethod`) for HTTP/JSON smoke
  testing — Python is not installed in this environment.
- Branch first, never edit on `main` (this repo's standing workflow rule).

---

## 7. Decisions that should not be revisited

These were explicitly confirmed with the user (via `AskUserQuestion`) or are
now locked permanent conventions in `CLAUDE.md` — do not re-litigate during
implementation without a clear new reason:

- No `context` parameter on `AnalyzeAsync` in this feature (Feature 10b's job).
- `AnalyzeAsync` only produces confident/unavailable, never humble (Feature 11's job).
- Pipeline wiring happens now, not deferred to Feature 11.
- Model is `claude-sonnet-5`, not Opus (project-locked decision, not a generic default).
- `AIMode` is a real enum with the two required serialization attributes.
- `AIResult` lives in `Core/Models`; `Sanitization → Core` is the correct
  dependency direction (never `Core → Sanitization`).
- The `IAnthropicMessagesClient` testability seam; the thin adapter is not
  unit tested, only smoke tested.
- Secrets never in `appsettings.json`; user-secrets (Dev) / `Section__Key`
  env var (elsewhere).
- `GetIncidentAsync` never re-invokes the AI service.
- `AnalyzeAsync` never throws — failures become `Unavailable` mode.
- Event cap (`truncatedEventCount`) is implemented in this feature, not deferred.

---

## 8. Known risks

- **SDK type names not verified by compilation** — based on skill-cached
  docs, not a live build against the installed NuGet package. Expect
  compiler-error-driven iteration during implementation step 4.
- **No typed model constant for `claude-sonnet-5` confirmed** — if the
  installed SDK version rejects raw string models, adjust at implementation
  time.
- **Real, temporary cost/latency exposure** — once wired, every
  `POST /incidents/reconstruct` call makes a real, billable Anthropic API
  call with no gate until Feature 11 lands. This is intentional per the
  agreed plan, but worth reconfirming comfort with before merging, since
  it's live from the moment this feature ships. No feature flag to disable
  it in non-Development environments is currently planned — flag to the
  user if one is wanted.
- **`ReconstructionServiceTests.cs` constructor signature break** — confirmed
  via grep to be the only direct-construction call site; if another test
  file constructs `ReconstructionService` directly and wasn't caught, it
  will fail to compile until updated.

---

## Implementation Checklist

Exact steps to follow, in order, when implementation begins:

- [ ] Branch off `main` (never edit on `main` directly, per this repo's workflow)
- [ ] Add `ProjectReference` from `Sanitization.csproj` → `Core.csproj`
- [ ] Add the Anthropic NuGet package to `IncidentTimeline.Sanitization.csproj`
- [ ] Create `src/IncidentTimeline.Core/Models/AIResult.cs` (`AIMode`, `AIResult`, `RootCauseHypothesis`, `TriggerEventRef`)
- [ ] Update `IIncidentAIService.cs` return type to `Task<AIResult>`
- [ ] Create `IAnthropicMessagesClient.cs` (seam interface)
- [ ] Create `AnthropicMessagesClient.cs` (real SDK adapter) — verify exact SDK type/method names against the installed package, fix via compiler errors
- [ ] Create `AnthropicIncidentAIService.cs` (prompt building, event cap, structured-output parsing, exception → unavailable mapping)
- [ ] Create `AnthropicSettings.cs`
- [ ] Add `"Anthropic"` section to `appsettings.json` (no `ApiKey`)
- [ ] Add `<UserSecretsId>` to `IncidentTimeline.Api.csproj`; run `dotnet user-secrets init` + `dotnet user-secrets set "Anthropic:ApiKey" "..."`
- [ ] Register `AnthropicSettings`, `AnthropicClient`, `IAnthropicMessagesClient`, `IIncidentAIService` in `Program.cs`
- [ ] Update `Incident.cs` (`Ai` type: `object?` → `AIResult?`)
- [ ] Update `ReconstructionService.cs` (constructor + call site + `GetIncidentAsync` read-path behavior)
- [ ] Update `ReconstructResponse.cs` (`Ai` property: computed `null` → real settable `AIResult?`)
- [ ] Add Moq + `ProjectReference` to `Core` in `IncidentTimeline.Sanitization.Tests.csproj`
- [ ] Extend `DiRegistrationTests.cs` with `IIncidentAIService` cases
- [ ] Create `AnthropicIncidentAIServiceTests.cs` (5 cases — see §5)
- [ ] Update `ReconstructionServiceTests.cs` constructor call sites + add 3 new cases (see §5)
- [ ] Confirm `IncidentTimeline.Api.Tests` needs no changes (verify `IncidentsControllerTests.cs` mocks the interface, not the concrete class)
- [ ] Update `docs/dev_notes.md` (Feature 10 done, eventId drift fix, secrets note, unconditional-call tracking item)
- [ ] Update `docs/design_document.md` (§8 eventId fix + truncatedEventCount example + humble-mode example; §4 footnote)
- [ ] Update `docs/api-spec.md` (eventId fix, humble-mode example, `ai` field description update)
- [ ] `dotnet build` — confirm no cyclic reference errors
- [ ] `dotnet test` — all new + existing tests pass
- [ ] Manual smoke test: real API key, POST `/incidents/reconstruct` against the seed dataset, confirm `ai` is a real confident-mode object
- [ ] Manual smoke test: simulate a failure path (bad key/model), confirm graceful `unavailable`-mode degradation, reconstruction still succeeds
- [ ] Confirm `GET /incidents/{id}` returns persisted `ai` without re-invoking the LLM
- [ ] Open PR (per this repo's workflow — never merge directly to `main`)

---

## Resume Prompt

Paste this into a new Claude Code session in this repo to continue:

> Read `SESSION_SUMMARY.md` at the repo root — it's a finalized, approved
> implementation handoff for Feature 10 ("LLM integration —
> `IIncidentAIService`, defines the `AIResult`/`ai` DTO") from
> `docs/mvp-sequencing.md`. All architecture decisions, exact type shapes,
> the file-by-file implementation approach, the test plan, and the
> Implementation Checklist are documented there. `CLAUDE.md` already
> contains four permanent conventions this feature established (secrets
> management, the `AIResult`/`AIMode` architecture, the read/write AI
> invocation contract, and the external-SDK testability-seam testing
> convention) — read those too so you don't re-derive or contradict them.
>
> Re-verify the plan's claims against the current state of the source files
> first (they may have changed since this summary was written), then
> implement Feature 10 exactly as designed, following the Implementation
> Checklist in order — all new files, all modified files, all tests, and all
> three documentation updates (`docs/dev_notes.md`, `docs/design_document.md`,
> `docs/api-spec.md`). Flag anything that's changed or doesn't match before
> proceeding. Branch first per this repo's workflow (never edit on `main`).
