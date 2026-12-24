# Incident Timeline System — Claude Code Context

## What this system does
.NET backend service that ingests logs, queue events, and deployment signals
from multiple sources, normalizes and sorts them chronologically, and exposes
the result via REST API as a clear incident story. Core metric: Time to Root
Cause (TTRC).

## Current Stage
POC pipeline (ingestion → normalization → reconstruction → REST API) is
complete; MVP work has started landing incrementally on top of it —
`ISanitizationService` has full PII scrubbing, `IIncidentAIService` has a
real Anthropic-backed implementation, `IIncidentContextRetriever` has a
static curated-corpus implementation (see Key Interfaces below), the
dual-mode AI gate (Feature 11) is live, and API key authentication is live.
3rd-Party Readiness stage (2026-08-25): a read-only
React SPA (`client/`) — LoginPage, IncidentListPage, IncidentDetailPage —
was pulled forward from its originally-planned Scaling Phase 1 slot; see the
Frontend row below and `docs/mvp-3rdparty-readiness-design.md` §3.

## Architecture
Data Sources → .NET Backend (Ingestion → Normalization → Chronological
Reconstruction) → REST API

Hard boundary: the deterministic reconstruction pipeline must remain
rule-based and fully auditable. AI is a future presentation layer only —
it must never be part of the reconstruction itself.

---

## Locked Decisions — Do Not Suggest Alternatives

| Decision | Choice |
|----------|--------|
| Backend | ASP.NET Core (C# / .NET 10) — REST API + normalization pipeline |
| DB | MongoDB Community via Docker — document model fits event storage |
| AI Provider (MVP+) | Anthropic SDK behind `IIncidentAIService` interface — Claude Sonnet 5 |
| Deployment | Docker / docker-compose — self-hosted, no vendor lock-in |
| Auth (MVP) | API key via `X-Api-Key` header — no JWT until multi-user needed |
| Frontend | React — not Blazor. Read-only v1 (`client/`) shipped 2026-08-25 via the 3rd-Party Readiness stage, pulled forward from its originally-planned Scaling Phase 1 slot; a pull-reconstruct screen (`POST /incidents/reconstruct/pull`, Seq-only) shipped 2026-08-26 — only severity/notes editing and the push-reconstruct form (`POST /incidents/reconstruct`) remain deferred there. |
| LLM call location | Stays in .NET — Python microservice extraction at Scaling Phase 2 only |
| Timeline storage | Never embedded in incident document — assembled at query time from events collection |
| Event-to-incident relationship | Re-query by window at read time — events are never tagged with incidentId |
| Deduplication ownership | Ingestion only — unique compound index on `{ timestamp, source, service, message }`. Normalization owns no dedup logic. |
| Secrets (API keys, tokens) | Never in `appsettings.json` — `dotnet user-secrets` for Development, `Section__Key` env var convention (e.g. `Anthropic__ApiKey`) for other environments. Same convention already used for `MongoConnector__*`. |

---

## Event Schema

| Field | Type | Notes |
|-------|------|-------|
| `timestamp` | string (UTC ISO 8601) | Always normalize to UTC at ingestion |
| `source` | enum: `logs`, `deployment` | `queue` added at MVP. Validated in code only — not a MongoDB schema enum. |
| `service` | string | e.g. `payment-api`, `order-processor` |
| `type` | string | `info`, `warn`, `error` for logs; `deploy_start`, `deploy_complete` for deployment |
| `message` | string | Human-readable summary only — see warning below |
| `anomaly` | bool | **Optional at ingestion. Seed/test use only — see rule below** |

### ⚠️ `message` field rule
`message` must be a human-readable summary — not a raw stack trace or extended
error dump. It is part of the deduplication index (unique compound index on
`{ timestamp, source, service, message }`). Keep it short regardless of the
note below: MongoDB 7.0 (the version pinned in `docker-compose.yml`) removed
the historical ~1024-byte hard index-key-length limit in 4.4+, so an
oversized `message` indexes and dedups normally today rather than hitting a
DB-level failure — but pre-4.4 MongoDB (or a downgrade) would silently
exclude an oversized key from the unique index instead of rejecting the
insert, letting a genuine duplicate slip past dedup undetected. Oversized
index keys also bloat the index and hurt comparison performance regardless
of version. **Nothing in the ingestion code currently enforces a length cap**
— this is a documented convention, not a guarded invariant (see
`dev_notes.md` item W). If extended detail (stack traces, raw payloads) is
needed, use a separate optional `detail` field. Never put stack traces in
`message`.

### ⚠️ `anomaly` field — ingestion contract rule
`anomaly` is pre-marked in the seed dataset for testing only. In production,
no caller knows which events are anomalous at ingestion time — that is what
the system surfaces. The ingestion DTO must treat `anomaly` as optional and
ignore it if absent. It must never be a required or expected ingestion field.
System-assigned anomaly flagging (Scaling Phase 1) belongs on the normalized
event record written by the pipeline, not on the ingestion DTO.

### ⚠️ `incidentId` — events never carry this field
Events are immutable once ingested. Reconstruction never writes back to the
events collection. There is no `incidentId` field on event documents.

---

## Incident Identity — Key Design Decision

`incidentId` is the stable primary key on the incidents collection, fully
decoupled from the time window. The window is a mutable field on the incident
record, not part of its identity.

**Reconstruct endpoint behaviour:**
- No `incidentId` in request → creates new incident record, returns generated ID
- `incidentId` provided → rebuilds timeline for new window, updates existing record, returns same ID

**Known gap: reconstruction and persistence are not atomic.** The original design
intent was a single atomic operation. The current `ReconstructionService.ReconstructAsync`
runs these steps in order:

1. Read the existing incident.
2. Re-query events, sanitize, and run the dual-mode gate. If the gate passes, make the
   Anthropic call, which can take up to `Anthropic:TimeoutSeconds`, 30s by default.
3. Write the full document with `ReplaceOneAsync(IsUpsert = true)`, with no
   version/optimistic-concurrency check.

The consequences:

- Concurrent writers to the same `incidentId` (a `PATCH`, or another reconstruct)
  are last-write-wins. Fields one caller set can be silently dropped.
- A `DELETE` that lands during the AI call is undone, because the upsert re-creates
  the record.

Documented, not fixed. See `dev_notes.md` item **AE**. Don't describe this path as
atomic, and don't build anything that assumes it is.

Incident metadata (`discoveredBy`, `severity`, `notes`, etc.) lives on the
incident record. Events are immutable once ingested.

---

## Collections

**events** — raw ingested events. Immutable after ingestion. Never modified
by reconstruction.

Indexes:
- `{ timestamp: 1, service: 1 }` — reconstruction window queries
- `{ timestamp: 1, source: 1, service: 1, message: 1 }` unique — deduplication

**incidents** — incident metadata and cached counts, keyed on `incidentId`.
Does NOT store a timeline array. The timeline is assembled at query time
by re-querying the events collection using the incident's stored window and
services filter.

### Incident document shape (what is and is not stored)

**Stored on the incident document:**
`incidentId`, `window`, `services`, `eventCount`, `anomalyCount`,
`discoveredBy`, `severity`, `notes`, `createdAt`, `updatedAt`, `ai` (null at POC)

**NOT stored — assembled at query time:**
`timeline` array. Every read of `GET /incidents/{id}` or the reconstruct
response re-queries the events collection for the current window.

### How GET /incidents/{id}/events works
Loads the incident document → reads current `window` and `services` → queries
events collection with those parameters + any additional query filters
(`type`, `anomaly`). Does not use a stored timeline. Always reflects the
current window, even after a window update.

---

## Key Interfaces
- `IIncidentAIService` — abstraction over LLM provider (MVP+). Implemented at
  MVP by `AnthropicIncidentAIService` (Anthropic SDK, model `claude-sonnet-5`
  per the locked decision, structured outputs via `output_config.format`).
  Swappable without architectural change (one class swap: Anthropic →
  OpenAI). Returns `AIResult` (defined in `IncidentTimeline.Core.Models`, not
  `Sanitization` — `Incident.Ai` lives in `Core` and `Core` must stay
  dependency-free, so `Sanitization` has a `ProjectReference` to `Core`,
  never the reverse). `AIResult` is a three-mode type (`confident` /
  `humble` / `unavailable`) — the implementation only ever produces
  `confident` or `unavailable`; `humble` mode is produced by the dual-mode
  gate (Feature 11, live — `ReconstructionService.EvaluateConfidentModeGate`,
  config section `ConfidentModeGate` / `ConfidentModeGateSettings`), which
  decides whether to call `AnalyzeAsync` at all: a gate-passing timeline goes
  to `AttemptConfidentAnalysisAsync` (context retrieval + the real Anthropic
  call), a thin-signal timeline gets a humble-mode `AIResult` built directly
  without ever calling the LLM. Default thresholds (all `IOptions`-configurable):
  1+ deployment event, 15+ total events, 2+ sources, within a 30-minute
  correlation window — all must pass for confident mode; any single failure
  routes to humble. See `docs/dev_notes.md`'s "Confident Mode Rules" table.
  Unlike other domain fields in this codebase
  (`source`, `type` are plain validated strings, not enums), `AIMode` **is**
  a real C# enum — deliberate exception, since code (the dual-mode gate)
  constructs it directly. This requires **both**
  `[BsonRepresentation(BsonType.String)]` on the property and a
  `JsonStringEnumConverter<AIMode>` subclass constructed with
  `JsonNamingPolicy.CamelCase` (a bare `[JsonConverter(typeof(JsonStringEnumConverter<AIMode>))]`
  serializes `"Confident"`, not the documented `"confident"` — the naming
  policy has to be baked into a converter subclass since attribute
  constructors can't take arguments), or it silently serializes as the wrong
  shape on one side or the other. `AnalyzeAsync` never throws — SDK/timeout
  failures are caught and mapped to `AIMode.Unavailable` with a `Reason`.
  Signature is `AnalyzeAsync(SanitizedTimeline timeline, IEnumerable<ReferenceIncident>? context, CancellationToken ct)`
  — the `context` parameter (Feature 10b) is injected into the prompt as a
  "similar past incidents" section and echoed back on `AIResult.ReferenceIncidents`
  (confident and unavailable modes only, never humble — see
  `IIncidentContextRetriever` below). `context` is nullable because the
  never-throws guarantee applies to a null argument too, not just the one
  real caller's normal (non-null) input — see `dev_notes.md` item **Y**. The Anthropic SDK client itself has no
  interface to mock, so it's wrapped in a project-owned
  `IAnthropicMessagesClient` seam (see Testing Rules). Only the reconstruct
  (write) path calls `AnalyzeAsync` — read endpoints (`GET /incidents/{id}`)
  surface the persisted `Incident.Ai` value and never re-invoke the AI
  service. The Anthropic API key is never in `appsettings.json` — see Locked
  Decisions. No retry/backoff policy is configured explicitly on
  `AnthropicClient` — this is a deliberate reliance on the SDK's own default
  retry behavior, not an oversight. `AnthropicClient` is registered as a DI
  singleton constructed once at startup from whichever `ApiKey` was resolved
  then — editing the `Anthropic:ApiKey` user-secret at runtime requires an
  app restart to take effect. `Thinking` is explicitly disabled on every
  request (`ThinkingConfigDisabled`) rather than left to the model's
  default, since this is a bounded, single-shot schema-constrained
  transform, not open-ended reasoning. `DescribeFailure` maps SDK exception
  types to short, curated `Reason` strings — raw exception text, response
  bodies, and request IDs must never reach the `Reason` field; that detail
  belongs only in the server-side log call.
- `IIncidentContextRetriever` — abstraction over retrieval of reference
  context (similar past incidents) injected into the LLM prompt (MVP+).
  Implemented at MVP by `StaticIncidentContextRetriever` — a 6-entry corpus
  embedded in code (same pattern as `AnthropicIncidentAIService`'s embedded
  system prompt/schema constants — no file loading), matched heuristically
  by service/type overlap with the current timeline, capped at
  `StaticContextRetrieverSettings.MaxResults` (`IOptions`-configurable,
  default 3). Swappable to a Qdrant-backed `VectorIncidentContextRetriever`
  at Scaling Phase 1 with no call-site change. The interface is documented
  as never-throws — a retrieval failure must degrade to an empty result,
  not fail the reconstruct call, since the future vector-DB implementation
  is a real network call and this one isn't. Only invoked from
  `ReconstructionService.AttemptConfidentAnalysisAsync`, which bundles
  retrieval with `AnalyzeAsync` into a single unit specifically so Feature
  11's dual-mode gate (live — see the `IIncidentAIService` entry above) can
  wrap both together — see `dev_notes.md` item **X**.
- `IEventSourceConnector` — abstraction over event pull sources (MVP+).
  First implementation: MongoDB connector. Each connector knows how to
  reach a specific source type and pull events for a given window.
  Swapping or adding connectors requires no pipeline changes.
- `ISanitizationService` — domain service (NOT ASP.NET Core HTTP middleware).
  Called explicitly in the reconstruction pipeline before `IIncidentAIService.AnalyzeAsync`.
  Takes `ReconstructedTimeline`, returns `SanitizedTimeline`. The type boundary
  makes it impossible to accidentally pass an unsanitized timeline to the LLM.
  POC: passive stub registered via DI — logs what it would strip, no real scrubbing.
  MVP: replaced with full PII scrubbing — no call-site changes needed.

---

## POC Feature Sequence

| # | Feature | Notes |
|---|---------|-------|
| 1 | Project scaffold | ASP.NET Core Web API, MongoDB driver, docker-compose |
| 2 | Ingestion endpoint | Push only at POC — batch POST, log + deployment events, seed dataset loaded here. Pull connector added at MVP. |
| 3 | Normalization pipeline | UTC timestamp parsing, source/type tagging. No dedup logic here — dedup is ingestion's responsibility. |
| 4 | Chronological reconstruction | Query events by window, sort, assemble ordered timeline at query time |
| 5 | Incident story endpoint | GET returning structured timeline JSON + incident metadata |
| 6 | ISanitizationService stub | Passive — logs what it would strip, registered via DI |

---

## Out of Scope for POC — Do Not Implement Early

- AI / LLM integration (MVP)
- Pull connector — `IEventSourceConnector` interface + MongoDB implementation (MVP)
- Queue depth as third source (MVP)
- Full PII scrubbing in ISanitizationService (MVP)
- API key authentication (MVP)
- React dashboard (Scaling Phase 1) — **superseded 2026-08-25:** a read-only v1 shipped early via the 3rd-Party Readiness stage; see the Locked Decisions `Frontend` row above. The PATCH/notes-editing and reconstruct-form UI remain out of scope.
- Qdrant / RAG / vector embeddings (Scaling Phase 1)
- Rule-based anomaly detection (Scaling Phase 1)
- Python microservice (Scaling Phase 2)
- Azure deployment (Scaling Phase 2+)
- JWT authentication (only when multi-user access is a real requirement)

---

## Testing Rules — Non-Negotiable

Every component gets a parallel unit test project. No exceptions, including
future components added at MVP, Scaling Phase 1, and beyond.

**Frontend carve-out (`client/`, added 2026-08-25):** the React SPA follows
the same "written alongside the feature, never after" discipline but with a
TypeScript-native equivalent, not the .NET pattern below — Vitest + React
Testing Library, colocated `*.test.tsx` files next to the source they test,
no separate `.Tests` project (xUnit doesn't apply to TypeScript). See
`docs/mvp-3rdparty-readiness-design.md` §3's own Testing section.

**Project naming convention:**
- `IncidentTimeline.Ingestion` → `IncidentTimeline.Ingestion.Tests`
- `IncidentTimeline.Normalization` → `IncidentTimeline.Normalization.Tests`
- `IncidentTimeline.Reconstruction` → `IncidentTimeline.Reconstruction.Tests`
- etc.

**What to test per component:**
- Ingestion: valid event accepted, missing required fields rejected, `anomaly`
  field optional (absent = accepted, not defaulted), duplicate dropped and
  counted in `duplicatesDropped`, second ingest of seed returns `duplicatesDropped: 32`
- Normalization: UTC conversion correct, source/type tagging applied,
  no dedup test cases (dedup belongs to ingestion tests)
- Reconstruction: events returned in chronological order, window filter
  correct, multi-service results correctly interleaved
- Incident record: new record created when no `incidentId` provided, existing
  record updated when `incidentId` provided, window is mutable on update
- Incident record (window update): after a window update, `GET /incidents/{id}/events`
  returns events matching the NEW window, not the original window — key
  correctness invariant for the re-query-by-window model

**Framework:** xUnit. Use a real MongoDB instance via docker-compose for
integration tests. Unit tests must not depend on a running database — use
interfaces and mock dependencies. Same rule for any external network
dependency (e.g. the Anthropic API): unit tests must not make real calls.

**External SDK clients with no interface or virtual members** (e.g. the
Anthropic SDK's `AnthropicClient`) must be wrapped in a small project-owned
interface (e.g. `IAnthropicMessagesClient`) so the service that uses it stays
fully mockable. The thin adapter implementing that interface is deliberately
NOT unit tested (no branching logic to cover) — verify it with one manual
smoke test against the real API before merge instead.

**When to write tests:** alongside the feature, not after. Do not generate
a component implementation without generating its test project in the same
response.

---

## Documentation Scope Rule

Whenever a change touches the API contract or a locked decision (new/changed
endpoint behavior, request/response fields, error status codes, config
options), **all three docs are in scope, not just `dev_notes.md`**:
`docs/dev_notes.md`, `docs/design_document.md`, `docs/api-spec.md`. Don't
resolve a `dev_notes.md` checklist item and leave `design_document.md`/
`api-spec.md` describing the old behavior — update them in the same change,
not as a follow-up item.

---

## Seed Dataset
File: `seed_events.json`
32 events, 2 services (`payment-api`, `order-processor`), 2 sources (`logs`, `deployment`).
Scenario: deploy at 14:03 → queue spike at 14:03:22 → cascading errors → downstream
impact at 14:07 → recovery by 14:15.
Load into MongoDB on container start for integration testing.
