# Incident Timeline System — Dev Notes
> Living document. Update as decisions are made or parked items are resolved.

---

## Pre-Implementation Review
> Issues surfaced during design review. Work through before or during the relevant stage.
> Full context lives in the design review conversation. Paste the issue letter to resume.

### 🔴 Resolve before writing POC code
- [x] **A** — Timeline storage model: don't embed timeline in incident document (16MB limit + atomicity). Events are assembled at query time.
- [x] **B** — Event-to-incident relationship: `GET /incidents/{id}/events` re-queries the events collection by the incident's current window and services filter. Events are never tagged with `incidentId`. Always reflects the current window, even after a window update.
- [x] **C** — Sanitization is a domain service, not HTTP middleware. Interface is `ISanitizationService`. Takes `ReconstructedTimeline`, returns `SanitizedTimeline`. Called explicitly in the reconstruction pipeline before `IIncidentAIService.AnalyzeAsync`. POC stub is passive — logs what it would strip, registered via DI from day one.
- [x] **J** — Deduplication ownership: ingestion owns exact-match dedup at write time via a unique compound index on `{ timestamp, source, service, message }`. Normalization owns no dedup logic. Near-duplicates that differ in content are valid distinct events.

### 🟡 Resolve before MVP goes live
- [ ] **AA (HIGH PRIORITY)** — Feature 10's confident-mode path (`AnthropicIncidentAIService`)
  has never been executed against the real Anthropic API — no API key was available during
  implementation or this follow-up fix session. All coverage is against mocked
  `IAnthropicMessagesClient` responses. Verify against a real key before relying on confident-mode
  output in any real environment: confirm the model actually cites `eventId`s matching what's
  shown in the prompt (a new cross-validation added in this session rejects responses that don't
  — see `AnthropicIncidentAIService.AnalyzeAsync`), and that the JSON schema validates end-to-end
  against real model output. **Amended by Feature 10b:** the prompt now also includes a "Similar
  past incidents" section when context is retrieved — real-API verification must also confirm the
  model treats these as supplementary background rather than parroting a matched corpus summary
  back as its own finding (the system prompt instructs this, but it's untested against the real
  API like everything else in this item).
- [ ] **AB** — Concurrent/overlapping `ReconstructAsync` calls share a single DI-singleton
  `AnthropicClient` instance; thread-safety is assumed (SDK presumed safe for concurrent use,
  similar to `HttpClient`) but not tested. Verify or add a concurrency test before this sees
  meaningful concurrent load.
- [x] **E** — Add `GET /incidents` list endpoint to spec (day-one usability).
  → resolved: returns a lean `IncidentSummaryDto[]` (`incidentId`, `window`,
  `services`, `eventCount`, `anomalyCount`, `severity`, `discoveredBy`,
  `createdAt`, `updatedAt`, `aiMode` — no `notes`, no timeline, no full `ai`
  object). No per-incident events re-query — uses the incident document's own
  cached `eventCount`/`anomalyCount`. No pagination at MVP; sorted by
  `updatedAt` descending. See `design_document.md` §8, `api-spec.md`.
- [x] **F** — Define LLM failure response: `ai: { "mode": "unavailable" }` not `ai: null`. → resolved: `ai.mode` is a 3-state enum (`confident`/`humble`/`unavailable`); see `design_document.md` §8.
- [x] **G** — Add `eventId` to `triggerEvent` in the MVP `ai` response schema. → resolved, see `design_document.md` §8.
- [x] **H** — Distinguish `ai: null` (not invoked) from `ai.mode: "unavailable"` (failed). → resolved together with F.
- [x] **I** — Add `maxItems: 1000` cap and 413 response to ingest endpoint spec. Must also apply
  to pull-sourced ingestion (`POST /incidents/reconstruct/pull`), not just `POST /events/ingest`.
  → resolved: `IngestionSettings.MaxItems` (default 1000, `IOptions`-configurable via the
  `Ingestion` config section) is enforced once, inside `IngestionService.IngestAsync`, before any
  mapping/normalization work — shared by both `POST /events/ingest` and
  `POST /incidents/reconstruct/pull` since both funnel through `IIngestionService`. Over-cap
  batches throw `MaxItemsExceededException`, mapped to HTTP 413 in both `EventsController` and
  `IncidentsController`. See item **T** for a caveat this introduces for the pull-connector path.
- [x] **D** — LLM context window strategy for large timelines. → resolved: no chunking/map-reduce at MVP, simple config-driven cap (`maxEventsForAnalysis`) prioritizing anomalous events, truncation reported. Chunked/hierarchical summarization deferred to Scaling Phase 1. See `design_document.md` §9.
- [x] **O** — Typed exceptions for `IEventSourceConnector`: `ConnectorException` (abstract) →
  `ConnectorUnavailableException` (502) for driver connection/server-selection failures,
  `ConnectorTimeoutException` (504) for the connector's own configured per-call timeout.
  `UnknownConnectorTypeException` (400) is a deliberate sibling, not a `ConnectorException`
  subclass — it fires before any connector is resolved (a caller input error, not a connector
  I/O failure), and folding it into the hierarchy would risk a future catch-all handler
  returning 502 for what should be a 400. **Extended 2026-07-08:** `PulledDocumentFormatException`
  (400) joins `UnknownConnectorTypeException` as a sibling for the same reason — a pulled
  document with a missing/malformed `timestamp` field is a data-validation failure raised by
  `IConnectorEventMapper`, not connector I/O, so it stays outside the `ConnectorException`
  hierarchy. Replaced an earlier fixup that had the controller catch a bare
  `System.FormatException`, which risked mis-reporting any unrelated `FormatException` in the
  call chain as "malformed pulled document."
- [x] **P** — Add `PATCH /incidents/{id}` for metadata-only updates (severity, notes, discoveredBy).
  → resolved: `PatchIncidentAsync` merges only `severity`/`notes`/`discoveredBy` — `window`/
  `services` remain reconstruct-only. A `null`/absent field in the request means "leave
  unchanged," not "clear the field." **Known MVP gap:** there is no way to explicitly clear
  a field back to `null` via either `PATCH` or `POST /incidents/reconstruct` — send `""`
  (empty string) as a workaround; this stores a real empty string, not a removed field
  (`[BsonIgnoreIfNull]` only suppresses true `null`). Solving this properly needs
  JSON-Patch-style (RFC 6902) semantics or a presence-tracking wrapper type to distinguish
  "field absent from the request body" from "field present with value null" — both are real
  complexity additions deferred to a Scaling Phase 1 candidate rather than built now.
  **Bug fixed alongside this item:** `ReconstructAsync`'s update path (used by both
  `POST /incidents/reconstruct` and `/reconstruct/pull`) previously overwrote
  `discoveredBy`/`severity`/`notes` unconditionally from the request — even to `null` when a
  window-only update omitted them — silently wiping any value a `PATCH` had set. Fixed to the
  same null-coalescing merge rule PATCH uses (`request.X ?? existing?.X`). A second, related
  bug was fixed in the same change: the reconstruct response echoed raw `request.*` values
  instead of the persisted, merged `incident.*` values. See `design_document.md` §6,
  `api-spec.md`.
- [x] **Q** — Add `DELETE /incidents/{id}` to spec.
  → resolved: hard delete of the `incidents`-collection document only — never touches the
  `events` collection (events are immutable and never tagged with `incidentId`, so nothing
  cascades; the underlying events remain queryable, just no longer grouped under that
  incident record). `204` on success, `404` if not found. No soft-delete/tombstone. See
  `design_document.md` §6, `api-spec.md`.
- [ ] **AE** — `PatchIncidentAsync` (item P) and `ReconstructAsync`'s update path both do
  read→mutate→full-document `ReplaceOneAsync` on the same `Incident` document keyed by
  `IncidentId`, with no version/optimistic-concurrency check. Two concurrent calls on the
  same incident — e.g. a `PATCH` setting `severity` racing a `POST /incidents/reconstruct`
  that's widening the window, an ordinary co-occurrence during live investigation, not a
  contrived edge case — can silently drop whichever write lands second, with no error
  surfaced to either caller.

  **Concrete failure sequence:** incident `inc-1` starts as `{ window: 14:00-14:20,
  severity: null }`. T1: engineer A calls `PATCH { severity: "high" }` — `PatchIncidentAsync`
  reads the document (`severity: null`). T2: before A's write lands, engineer B calls
  `POST /incidents/reconstruct { incidentId: "inc-1", window: 14:00-14:30 }` (no `severity`
  in the body) — `ReconstructAsync` reads the *same* starting document (`severity: null`).
  T3: A's write completes — `{ window: 14:00-14:20 (unchanged), severity: "high" }`; A gets
  `200 OK`, correctly reflecting what A just wrote. T4: B's write completes (reconstruct is
  slower — event re-query, sanitization, and if the dual-mode gate passes, a live Anthropic
  call, so this can take seconds) — B's `Incident` was built from its T2 snapshot, so
  `Severity = request.Severity ?? existing?.Severity` resolves to `null ?? null → null`;
  writes `{ window: 14:00-14:30 (B's new window), severity: null }`. Result: `severity:
  "high"` is silently gone, even though B never mentioned `severity` — no error, no
  conflict signal to either caller.

  **Why this is new exposure, not a pre-existing risk being carried forward:** before item P,
  `ReconstructAsync` was the only writer of an `Incident` document, so this race could only
  occur between two concurrent reconstruct calls on the same `incidentId` — an unusual,
  narrow scenario (accidental double-submit or a buggy automated caller). `PATCH`'s entire
  purpose — annotating severity/notes while an incident is actively being investigated —
  makes it ordinary, expected workflow for a `PATCH` and a window-widening reconstruct on the
  same incident to happen close together in time. This turns a narrow edge case between two
  copies of the same operation into an everyday collision surface between two different,
  commonly-co-occurring operations.

  **Decision (documented, not fixed, at MVP):** left unprotected given MVP's
  single-user/localhost-only deployment scope (Parked Item 4) — real concurrent
  multi-engineer collisions on the same incident are still uncommon at this stage, and a fix
  (e.g. a version/`UpdatedAt` filter on `ReplaceOneAsync`, failing/retrying on mismatch) is
  real scope beyond this item. Revisit if/when multi-user access becomes a real requirement
  (see Parked Item 4's JWT trigger, which is the same "multi-user" inflection point).

  **Also affects `DELETE` (recorded 2026-12-24):** item Q's `DELETE /incidents/{id}` is
  a third concurrent operation exposed to the same gap. `ReconstructAsync` writes via
  `IIncidentRepository.UpsertAsync`, which is `ReplaceOneAsync(..., IsUpsert = true)`. If a
  `DELETE` lands after the reconstruct call has read `existing` but before its write, for
  example during the up-to-30s Anthropic call, the upsert re-creates the deleted
  document under the same `_id`/`incidentId`. The `DELETE` returned `204`, but the
  incident is back. Fixed by the same remedy as above: a version/`UpdatedAt` filter
  with `IsUpsert = false` on the update path.

  **Widened reachability (2026-08-26):** `NewReconstructionPage` (`client/`, see
  `docs/mvp-3rdparty-readiness-design.md` §3) puts `POST /incidents/reconstruct/pull`'s
  update path — the same read→mutate→`ReplaceOneAsync` this item describes — one click
  away in the SPA, where before it was reachable only by calling the API directly. This
  doesn't change the underlying race or its likelihood on its own; the deferral decision
  above still holds and still depends on the third party's real concurrent-user count.
  Flagging only because "reachable via a UI button" makes an accidental double-submit (a
  user double-clicking Pull & reconstruct, or two engineers both landing on the same
  incident's window from the list page) a slightly more ordinary way to trigger this than
  a hand-rolled API call was.

  **Related, pre-existing, and not something this screen changes:**
  `PullReconstructionService`'s ingest-then-reconstruct sequence
  (`ReconstructFromConnectorAsync`) is two non-transactional writes — events are ingested
  (and deduped) first, then `ReconstructionService.ReconstructAsync` persists the incident
  record. A failure between the two (process crash, connection drop) leaves events
  persisted with no incident record yet pointing at them. Not a correctness bug: a retry
  is safe, since ingestion's dedup index means the re-pull's events collapse cleanly onto
  what already landed rather than duplicating.
- [x] **R** — Add explicit PII disclaimer to API docs: sanitization is best-effort, not guaranteed.
  → resolved: added to `api-spec.md`'s "Notes for implementation" alongside the `ISanitizationService`
  implementation itself (item **9** — see Parked Item 10 for the full category scope decision).
- [ ] **S** — `POST /incidents/reconstruct/pull` resolves the connector, pulls from the external
  source, and writes through ingestion *before* `ReconstructionService.ReconstructAsync` checks
  whether the supplied `incidentId` actually exists (that check is what turns a bad `incidentId`
  into a 404 today). A client with a typo'd `incidentId` still pays for a full external connector
  round-trip and a real events write before getting a 404. Not a correctness bug — pulled events
  are legitimate and deduped regardless of whether the incident is found — but ideally the
  incidentId-existence check would run before pulling from a potentially slow external source.
  Move the existence check earlier in `PullReconstructionService.ReconstructFromConnectorAsync`
  (before `connector.PullEventsAsync`) when this is picked up.
- [ ] **T** — The new per-batch `maxItems` cap (item I) interacts with the pagination-less Mongo
  connector (item S's underlying `Find().ToListAsync()` — see Parked Item 6's "Mongo connector —
  known limitations" note): a busy window that would have returned more than `maxItems` pulled
  documents now fails the entire `POST /incidents/reconstruct/pull` call outright with 413,
  rather than gracefully paginating or truncating. Not a regression — an unbounded pull was
  already a latent risk before the cap existed — but the cap makes the failure mode explicit and
  user-facing instead of silently loading everything. Do not implement pagination as part of
  resolving this; the fix belongs alongside whichever future work adds real pagination/streaming
  to `IEventSourceConnector` (flagged here, not scheduled). Separately, the 413 response body
  currently only returns `{ error: "<message>" }`, matching this API's convention everywhere
  else; `MaxItemsExceededException` carries `Count`/`MaxItems` as typed properties internally, so
  exposing them as structured response fields (for a client that wants to auto-split and retry)
  would be a controller-only change if ever picked up — not implemented now since no current
  caller needs it and it would change the API's error-shape convention.
- [ ] **T.2** — Same gap as item T, second occurrence: the Seq connector
  (`docs/mvp-3rdparty-readiness-design.md` §1) also assumes its single
  Events API call returns everything in the window, with no pagination
  handling — documented there as a known v1 limitation, same treatment as
  T. Not resolved here either; flagged so a future pagination/streaming fix
  to `IEventSourceConnector` is known to need to cover both connectors, not
  just Mongo.
- [x] **U** — App startup crash: `builder.Services.AddExceptionHandler<GlobalExceptionHandler>()`
  combined with the parameterless `app.UseExceptionHandler()` throws `InvalidOperationException`
  at startup ("Either the 'ExceptionHandlingPath' or the 'ExceptionHandler' property must be
  set...") — a known ASP.NET Core inconsistency where `AddExceptionHandler<T>()` alone does not
  satisfy the middleware's own startup guard (see dotnet/aspnetcore#50049). Present since the
  global exception handler was added in PR #11 (`1b9fc6f`); never caught because the test suite
  never exercises full app hosting startup. → resolved: added `builder.Services.AddProblemDetails();`
  alongside the existing registration in `Program.cs`. Found and fixed incidentally while
  manually verifying item I via a real `dotnet run` instance — flagging because it means the app
  could not have started via `dotnet run`/Docker at all prior to this fix, despite the full test
  suite passing.
- [x] **V** — `docs/api-spec.md` §1 and §5's "Error responses" tables, and
  `docs/design_document.md` §8's pull-endpoint error list, did not mention `413` even though item
  I added a 413 response to both `POST /events/ingest` and `POST /incidents/reconstruct/pull`.
  → resolved: added a `413 | Batch exceeds configured maxItems cap` row to both tables in
  `api-spec.md` and to the error list in `design_document.md` §8.
- [ ] **W** — `IngestEventDto.Message` has no length validation (no `[MaxLength]`/`[StringLength]`)
  despite CLAUDE.md's documented `message`-length convention tied to MongoDB's unique compound
  dedup index (`{ timestamp, source, service, message }`). Nothing in the ingestion pipeline
  (`IngestEventDto` → `IngestionService.Map` → `MongoEventRepository.BulkInsertAsync`) enforces
  this at any layer — a caller can ingest an arbitrarily long `message` today. Discovered
  incidentally while answering a question during the `ISanitizationService` (item 9) closeout
  review — unrelated to sanitization itself (`SanitizationService` has no length-based logic; it
  scans/redacts `message`/`detail` in full regardless of size, so this isn't a sanitization bug).

  **Correction to the original rationale, surfaced during the same review:** the "1024-byte limit
  → false duplicate matches" framing describes pre-4.4 MongoDB behavior (a hard index-key-length
  limit that, if disabled via `failIndexKeyTooLong: false`, would silently exclude an oversized
  key from the unique index rather than reject the insert — letting a genuine duplicate slip past
  dedup undetected, not cause a false *positive* match). MongoDB removed that hard limit in 4.4+.
  This project's `docker-compose.yml` pins **`mongo:7.0`**, so on the version actually run here,
  an oversized `message` indexes and dedups normally with no special DB-level failure mode at
  all — this was corrected in `CLAUDE.md`, this file's own Schema Rules section, and
  `design_document.md`'s `message` field rule, plus the `api-spec.md` ingest table row, to stop
  repeating the stale claim. The C# validation gap is real and worth closing regardless of
  MongoDB version (oversized index keys still bloat the index and hurt comparison performance),
  but the specific failure mode originally cited no longer applies to this project's pinned
  MongoDB version.

  **When picked up, resolution should include:**
  1. Add an explicit length guard (e.g. `[MaxLength(1024)]` or equivalent validation) to
     `IngestEventDto.Message` only — `detail` is deliberately unconstrained per CLAUDE.md and
     should stay that way.
  2. **Empirically verify against the real container** (`docker-compose up mongodb`, insert a
     matching pair of >1024-byte duplicate documents directly and via the ingest endpoint) rather
     than relying on documented MongoDB version history alone — confirm dedup actually behaves as
     expected on `mongo:7.0` before closing this item, since the "should be fine on 7.0" reasoning
     above hasn't been tested against this project's actual container.

  See also item **W.2** for the related LLM-prompt-specific `Detail` truncation concern
  introduced by Feature 10.
- [x] **W.2** — When `AnthropicIncidentAIService.BuildUserPrompt` sends
  `TimelineEventEntry.Detail` to the LLM (Feature 10), it must be capped per-event —
  `Detail` has the same "no enforced length cap" gap as `Message` (item **W**), but the
  consequence differs: instead of MongoDB index bloat, an uncapped `Detail` (e.g. a full
  raw stack trace) inflates LLM token cost and dilutes prompt signal-to-noise, multiplied
  across up to `MaxEventsForAnalysis` (default 500) events. → resolved: capped at
  `AnthropicSettings.MaxDetailCharsForAnalysis` (default 500 chars — enough for an
  exception type + message + a few stack frames, the identifying signal for a root-cause
  hypothesis) with a `"…[truncated]"` marker on cut. Distinct from item **W**, which is
  about `IngestEventDto.Message` validation at ingestion time / MongoDB dedup index
  bloat — this is scoped to `AnthropicIncidentAIService`'s prompt construction only and
  never affects the persisted event or the `ai` response schema.
- [ ] **AG** — `IncidentEvent.Detail` has no producer anywhere in the ingestion pipeline,
  on either the push or pull path. `IngestEventDto` has no `Detail` property;
  `IngestionService.Map` never sets `IncidentEvent.Detail`; `PulledEvent`
  (`src/IncidentTimeline.Connectors/Models/PulledEvent.cs`) has no `Detail` property either;
  `PullReconstructionService.ToIngestEventDto` doesn't map one. The seed dataset
  (`seed/seed_events.json`) has no `detail` fields either. Meanwhile every downstream
  consumer already assumes it can be populated — `EventDetailDto`, `ISanitizationService`
  (redacts `message`/`detail` in full per item W's note), and
  `AnthropicIncidentAIService.BuildUserPrompt` (capped at
  `AnthropicSettings.MaxDetailCharsForAnalysis`, item **W.2**) — so `Detail` is fully wired
  for reads but has been silently `null` for every event ever ingested. Discovered while
  implementing the Seq connector (`docs/mvp-3rdparty-readiness-design.md` §1): its `message`
  mapping needed somewhere to route rendered-message overflow on truncation, and there
  turned out to be no real field to route it to. **Decision:** not fixed now — Seq's
  `message` truncation simply discards the overflow for v1 (same treatment as item W), since
  wiring `Detail` through would mean touching `IngestEventDto`/`IngestionService` (Ingestion
  project), an ingestion-contract change beyond this connector's own scope. **When picked
  up:** add `Detail` to `IngestEventDto` (optional, unconstrained per the existing
  `message`/`detail` split in CLAUDE.md and item W item 1), wire it through
  `IngestionService.Map` and `PullReconstructionService.ToIngestEventDto`, add it to
  `PulledEvent`, and update CLAUDE.md's Event Schema table + `design_document.md`/`api-spec.md`
  per the Documentation Scope Rule, since this changes the ingestion request contract.
- [x] **X** — Feature 10 (`IIncidentAIService`/`AnthropicIncidentAIService`) wires
  `AnalyzeAsync` unconditionally into every `POST /incidents/reconstruct` call — there is no
  gate yet deciding whether to call the LLM at all. Every reconstruct call today makes a real,
  billable Anthropic API request (confident-mode attempt), even for thin-signal incidents that
  should arguably skip the call entirely and go straight to humble mode. This is a deliberate,
  temporary state: Feature 11 (dual-mode gate) is what adds the confident/humble threshold check
  *before* the LLM call and will short-circuit this. Resolve by having Feature 11 wrap the
  `ReconstructionService` call site with the gate from `design_document.md` §9 ("Dual-mode
  runtime behaviour"), calling `AnalyzeAsync` only when the confident-mode thresholds are met and
  constructing a `humble`-mode `AIResult` directly in .NET otherwise.

  **Amended by Feature 10b:** `ReconstructionService` now bundles context retrieval
  (`IIncidentContextRetriever.GetRelevantContextAsync`) and `AnalyzeAsync` into a single private
  `AttemptConfidentAnalysisAsync` method, called unconditionally today for the same reason
  `AnalyzeAsync` alone was unconditional before. Feature 11's gate must wrap this single method
  call, not `AnalyzeAsync` alone — this ensures a thin-signal incident that resolves to humble
  mode never pays for context retrieval either (relevant once Scaling Phase 1 swaps in
  `VectorIncidentContextRetriever`, a real vector-DB call). Humble-mode `AIResult`s constructed
  directly in .NET must leave `ReferenceIncidents` unset/null — humble mode never retrieves
  context, by design (see the Locked Decisions "Reference-incident context scope" row).

  → resolved: `ReconstructionService.ReconstructAsync` now calls
  `EvaluateConfidentModeGate(sanitized, gateSettings.Value)` immediately after sanitization and
  before `AttemptConfidentAnalysisAsync`. Thresholds come from `ConfidentModeGateSettings`
  (config section `ConfidentModeGate`), matching the "Confident Mode Rules" table below — these
  are now live and enforced, not just documented defaults. On any threshold failure,
  `BuildHumbleResult` constructs a `humble`-mode `AIResult` directly in .NET;
  `AttemptConfidentAnalysisAsync` — and therefore both context retrieval and the LLM call — is
  never invoked in that case. `PullReconstructionService.ReconstructFromConnectorAsync` inherits
  the gate automatically (it delegates entirely to `ReconstructionService.ReconstructAsync`, no
  separate AI-invocation path), so both push and pull reconstruction are covered with no
  additional change. See item **AC** for implementation decisions not fully specified by the
  original design docs.

  **Real-API verification note (relevant to item AA):** before Feature 11, any reconstruct call
  reached `AnalyzeAsync` unconditionally, so manual verification of item AA only required any
  reconstruct call. As of Feature 11, real-API verification requires a gate-passing
  (confident-shaped: 1+ deployment event, 15+ events, 2+ sources, within 30 minutes) payload —
  a thin manual test payload that previously reached the LLM will now resolve to `humble` and
  never call the API.

- [x] **AC** — Feature 11 implementation decisions not fully specified by `design_document.md`/
  `api-spec.md` at the time this item was picked up, resolved with the user before implementation:
  - **Correlation window** is the full event span (`latest − earliest` timestamp across *all*
    events in the sanitized timeline), evaluated as a threshold like the other three — not a
    filter on which events count toward them. Now documented directly in `design_document.md`
    §9, not only here.
  - **Most anomalous event** (humble mode's `mostAnomalousEvent`): the earliest event with
    `anomaly == true`; if none are flagged, the earliest event with `type == "error"`; if
    neither exists, the field is omitted. Same-timestamp ties are broken by the timeline's
    original event order (`OrderBy`'s stable sort) — undefined by the original spec, calling it
    out rather than leaving it silent.
  - **`reason`/`missingSignal` scope**: both enumerate **every** failed confident-mode
    condition, not a partial subset. The pre-existing worked example in `design_document.md`/
    `api-spec.md` turned out to cite a different partial subset of failed conditions in `reason`
    vs. `missingSignal` (internally inconsistent with itself for its own numbers — 8 events < 15
    also fails but wasn't listed in the old `missingSignal`), so it wasn't a literal spec to
    replicate. Both docs' worked humble-mode examples were rewritten to be consistent with this
    rule.
  - **Settings naming**: `ConfidentModeGateSettings` (config section `ConfidentModeGate`) —
    named for what it configures (confident-mode thresholds), matching how `AnthropicSettings`/
    `StaticContextRetrieverSettings` are named for their own scope rather than the broader
    feature area, even though every doc calls the feature itself "the dual-mode gate."

- [x] **Y** — `AnthropicIncidentAIService.AnalyzeAsync`'s "never throws" guarantee had an
  unguarded gap introduced by Feature 10b: the `context` parameter was dereferenced
  (`context.ToList()`) before the `try` block, so a caller passing `context: null` would throw
  `ArgumentNullException` straight out of `AnalyzeAsync`, uncaught. Currently unreachable —
  `ReconstructionService.AttemptConfidentAnalysisAsync` is the only caller and always passes a
  real (possibly empty, never null) list — but the guarantee as documented was false in the
  general case. Found during Feature 10b closeout review, before merge. → resolved:
  `context?.ToList() ?? []` treats a null argument the same as an empty one — no exception, no
  behavior change for the one real caller. **Follow-up from code review:** the parameter was
  declared non-nullable (`IEnumerable<ReferenceIncident> context`) while the implementation
  defended against null anyway — an annotation/behavior mismatch. Resolved by declaring the
  parameter `IEnumerable<ReferenceIncident>? context` on both `IIncidentAIService` and
  `AnthropicIncidentAIService`, so the signature honestly reflects what the never-throws
  guarantee actually covers instead of claiming non-null while defending against null.
- [x] **Z** — `IIncidentContextRetriever`'s documented "never throws" contract (see
  `CLAUDE.md`/`design_document.md`) was not defended by the call site —
  `ReconstructionService.AttemptConfidentAnalysisAsync` had no try/catch around
  `contextRetriever.GetRelevantContextAsync(...)`. Inert at MVP (`StaticIncidentContextRetriever`
  has no I/O, genuinely cannot throw), but the contract exists specifically so the Scaling Phase 1
  `VectorIncidentContextRetriever` (a real Qdrant network call) can't turn a nice-to-have
  enrichment into a failed reconstruct call. Found during the same closeout review. → resolved:
  `AttemptConfidentAnalysisAsync` now wraps the retrieval call in a try/catch (mirroring
  `AnthropicIncidentAIService.AnalyzeAsync`'s own caller-cancellation-aware pattern — excludes
  `OperationCanceledException` so caller-initiated cancellation still propagates), logs a warning,
  and degrades to empty context rather than failing the reconstruct call.

  **Known gap for Scaling Phase 1, flagged in code review (not yet a bug — inert until
  `VectorIncidentContextRetriever` exists):** the catch filter is `ex is not
  OperationCanceledException`, which excludes *every* `OperationCanceledException` regardless of
  source. `AnthropicIncidentAIService.AnalyzeAsync` faces the identical problem one call away and
  solves it with `when (!cancellationToken.IsCancellationRequested)` — that distinguishes "our own
  internal timeout fired" (should be caught and degraded) from "the caller's token was cancelled"
  (should propagate). `AttemptConfidentAnalysisAsync`'s catch doesn't make that distinction. Today
  this is inert — `StaticIncidentContextRetriever` has no I/O and cannot throw at all, let alone
  time out. But `VectorIncidentContextRetriever` (a real Qdrant network call) will likely have its
  own internal timeout, and when it does, an `OperationCanceledException` from that internal
  timeout would bubble straight out of `AttemptConfidentAnalysisAsync` uncaught — turning exactly
  the "nice-to-have enrichment must not fail reconstruct" case this whole try/catch exists for into
  an unhandled exception. Whoever builds `VectorIncidentContextRetriever` should apply the same
  `cancellationToken.IsCancellationRequested` guard used in `AnthropicIncidentAIService.AnalyzeAsync`
  to this catch clause at the same time.

- [x] **AD** — `GET /incidents/{id}/events`'s response DTO hadn't caught up to the schema
  `design_document.md`/`api-spec.md` already documented: `IncidentEventsResult` was missing
  `incidentId`/`filters` and used `total` instead of the documented `eventCount`; and the same
  `EventTimelineItem` DTO was reused for both the lean `timeline[]` array (`POST /incidents/reconstruct`,
  `GET /incidents/{id}`) and the full `/events` detail array, leaking `id` into `timeline[]` where
  the docs never show it. → resolved (Feature 12): split into `TimelineEventDto` (lean) and
  `EventDetailDto` (`id`/`ingestedAt`/`normalizedAt`), and added the missing envelope fields to
  `IncidentEventsResult`. No `design_document.md` changes were needed — the target shape was
  already documented there; only the code needed to catch up. `filters` is always a present
  object (`{}` when nothing was filtered) with only its inner `type`/`anomaly` keys conditionally
  omitted — an interpretation of "omitted fields were not filtered on" that isn't spelled out
  verbatim in either doc. Closeout review also caught a genuine `api-spec.md` inaccuracy while
  auditing this same DTO pair: the `anomaly` field on both `timeline[]` and `/events` full-detail
  entries was documented as a non-nullable `bool` ("otherwise `false`"), but the code has always
  passed `IncidentEvent.Anomaly` (`bool?`) straight through unmodified. Coercing to `false` would
  assert "confirmed not anomalous" for an event that was simply never evaluated — not accurate for
  non-seed data. Resolved by correcting `api-spec.md` to `bool | null` rather than changing the
  code to match the (wrong) doc.
- [ ] **AF** — Code review of Feature 13 (API key auth, `feat/api-key-auth`)
  found two untested behaviors in `Program.cs`'s auth wiring: (1) the startup
  fail-fast throw when `ApiKey:Key` is blank
  (`throw new InvalidOperationException(...)`) has no test coverage; (2) the
  real ASP.NET Core pipeline wiring — `AddAuthentication`/`AddScheme`,
  `AddAuthorization`'s `FallbackPolicy`, and the
  `UseAuthentication`→`UseAuthorization`→`MapControllers` ordering — is only
  exercised indirectly: the one existing test
  (`ApiKeyAuthenticationHandlerTests`) unit-tests `ApiKeyAuthenticationHandler`
  in isolation via a hand-built `DefaultHttpContext`, and would still pass
  even if the scheme name were mistyped or the middleware were ordered wrong.
  Root cause: no test in this codebase has ever booted the real host — every
  existing test instantiates the class under test directly with mocked
  dependencies. **Recommended fix (not yet implemented):** a
  `WebApplicationFactory<Program>` fixture with `IMongoDatabase` mocked (needed
  regardless of which gap is targeted, since
  `MongoDbIndexInitializer.InitializeAsync()` runs unconditionally at startup,
  before the `ApiKey:Key` check) plus the controller-facing service interfaces
  (`IReconstructionService`, `IPullReconstructionService`, `IIngestionService`)
  mocked, so the real pipeline runs without touching a real database — stays a
  unit test per this doc's non-negotiable no-real-database rule. Deliberately
  not the shared `IncidentTimeline.IntegrationTests` harness, which
  `mvp-sequencing.md` already defers until the File connector lands post-MVP
  (**note, added when the Seq connector shipped first:** Seq's own v1 scope
  carries no automated integration suite either — see item **T.2** and
  Parked Item 9 — so this harness's build trigger still hasn't fired; the
  "until the File connector lands" framing here is now stale but the
  deferral itself still holds).
  Requires `public partial class Program { }` in `Program.cs` (new type, no
  behavior change) and a new `Microsoft.AspNetCore.Mvc.Testing` package
  reference in `IncidentTimeline.Api.Tests` — first use of
  `WebApplicationFactory` in this repo, worth flagging explicitly for whoever
  picks this up. Small, bounded scope on a security-relevant feature — a
  reasonable candidate to close before MVP wrap-up if time allows; safe to
  defer post-MVP otherwise, same tone as items **AA**/**AB** above — not a
  merge blocker for Feature 13's PR.
- [ ] **AH** — `IncidentListPage`/`IncidentDetailPage`'s initial implementation
  (React SPA, `docs/mvp-3rdparty-readiness-design.md` §3) shipped with a
  stale-fetch race: neither page's data-loading effect guarded against a
  slower response landing after a newer one (fast incident-to-incident
  navigation) or after unmount, and Retry called an unguarded imperative
  `load()` with no cancellation. Fixed before the PR was opened (`cancelled`
  flag + a `reloadKey`-driven effect), but the fix itself has no regression
  test — nothing simulates two out-of-order responses or an unmount-mid-fetch
  to prove the guard actually works.
- [x] **AI** — `feature/detail-page-polish`'s second font-size pass scoped the
  timeline pill-size increase to `.timeline .pill` rather than the shared
  `.pill` class, deliberately leaving `IncidentListPage`'s table pills at
  their original bumped size. The two pages now use different pill sizes
  by design, not oversight — the List page's sizing was already confirmed
  correct before the Detail page's timeline was flagged as still reading
  small, and widening the shared `.pill` rule would have silently changed
  a page nobody asked to revisit.

### 🟢 Resolve before Scaling Phase 1
- [ ] **K** — Define empty window response (200 + empty timeline, incident record still created).
- [ ] **L** — Add `reconstructedAt` + `isStale` flag to incident record.
- [ ] **M** — Define seed loading mechanism (mongo-init script in docker-compose, not application code).
- [ ] **N** — Add API note: `anomaly` flag is unreliable until Scaling Phase 1 assigns it via rule-based detection.
- [ ] **AJ** — `IncidentDetailPage` known UI polish gaps, found via live manual testing
  (2026-08-26) against a real `docker-compose up` stack with confident-mode AI results.
  Not fixed now — both held deliberately for a later pass, per explicit direction:
  - **Real estate:** `.detail-main`/`.detail-layout` were widened (`max-width: 1240px` →
    `min(94vw, 1600px)`; AI panel column `minmax(300px,360px)` → `minmax(340px,420px)`,
    `client/src/index.css`), which helped, but on a large screen there's still visibly
    unused width beyond that. Left as-is rather than chasing further — diminishing
    returns without a clearer target (e.g. a real max content width vs. true fluid
    full-width) to design against.
  - **AI panel scroll:** `.detail-layout .ai-panel` was changed from bare `position:
    sticky` to sticky + `max-height: calc(100vh - 3rem)` + `overflow-y: auto`, intended
    to let a long AI analysis (many hypotheses, a long reference-incidents list) scroll
    within its own bounded box independent of the Timeline column. Manually verified
    this is still not fully self-contained: the panel does scroll on its own, but
    reaching its true bottom still requires also scrolling the Timeline/page further —
    root cause not fully diagnosed (leading theory: before the sticky offset is reached,
    the panel's box extends below the viewport fold in normal document flow, so part of
    it is clipped by the viewport rather than reachable via its own `overflow-y`, until
    page scroll pushes it into its stuck position). Needs a proper look at the sticky +
    nested-scroll interaction, not another blind CSS tweak.
- [ ] **AK** — `NewReconstructionPage`'s submit button visibly grows/reflows while
  submitting: the spinner adds inline width and the label swaps to longer staged text
  ("Pulling & reconstructing..." → "Still working — contacting AI service..."), both
  rendered inside the button itself. Found via live manual testing (2026-08-26), same
  session as item AJ. Not fixed now, per explicit direction — flagged with a concrete
  fix direction for whoever picks it up: keep the button's label static (e.g. always
  "Pull & reconstruct", just `disabled` while submitting) and move the spinner + staged
  status text into a separate status element next to/below the button (`.btn-row` in
  `client/src/pages/NewReconstructionPage.tsx`/`client/src/index.css`), so the button's
  own size stays constant across idle/submitting and only the separate status area
  grows/wraps.

---

## 📌 Parked Items

### 1. Seed Dataset Structure
**Action before:** Feature 2 (ingestion endpoint)
**Why it matters:** The seed dataset directly informs the event schema. Nail the schema before writing the ingestion endpoint — changing it later cascades through the normalization and reconstruction pipeline.

**What to define:**
- Event schema fields: `timestamp` (UTC), `source` (logs / deployment / queue), `service`, `type`, `message`, `anomaly` (bool)
- Realistic incident scenario: deploy event → queue depth spike → downstream processing errors
- ~20–30 events across 2 sources, clear root cause pattern matching the professor doc example (deploy at 14:03, queue spike at 14:03:22, downstream errors by 14:07)
- Ask Claude Code to generate the seed JSON once schema fields are agreed

---

### 2. Python Microservice — Deferred to Scaling Phase 2
**Action at:** Scaling Phase 2
**Current decision:** LLM call stays in .NET behind `IIncidentAIService` at POC/MVP.

**Trigger for extraction:** When Qdrant + RAG complexity grows — `qdrant-client` and `sentence-transformers` are Python-native and RAG logic belongs alongside LLM calls.

**How to extract when ready:**
- `IIncidentAIService` in .NET becomes an HTTP client calling the Python service
- Python service exposes: `/summarize`, `/hypotheses`, `/embed`, `/retrieve`
- Add Python container to docker-compose — no other architectural change needed

---

### 3. LLM Provider — Anthropic at POC/MVP
**Current decision:** Anthropic SDK for development velocity (Claude Code tooling).
**Swap cost:** One class implementing `IIncidentAIService` — no architectural impact.
**Revisit when:** Moving to team project or job context where OpenAI/Azure OpenAI is standard.

---

### 4. Authentication Evolution
**Current decision:** API key via `X-Api-Key` header, value from environment config. MVP scope. **Implemented** (Feature 13) as a custom `ApiKeyAuthenticationHandler` (`AuthenticationHandler<ApiKeyAuthenticationSchemeOptions>`) registered via `AddAuthentication`/`AddScheme`, gated globally via `AddAuthorization`'s `FallbackPolicy` rather than per-controller `[Authorize]` attributes — every current and future endpoint is covered by default with nothing to remember per action.
**Do NOT implement JWT early** — no multi-user requirement at MVP (YAGNI).
**Upgrade path:** ASP.NET Core auth pipeline — JWT is additive, not a rewrite, when multi-user access is a real requirement. Confirmed by the implementation: the `FallbackPolicy` scheme name is the only thing a second scheme needs to slot in alongside.

**Implementation decisions made when Feature 13 was picked up, not fully specified by this doc or `design_document.md`/`api-spec.md` beforehand:**
- **Fail fast at startup** if `ApiKey:Key` is unconfigured (blank) — throws `InvalidOperationException` rather than warning and continuing (the pattern used for `Anthropic:ApiKey`). Deliberately different from the Anthropic case: a blank Anthropic key has a safe degraded mode (`AIMode.Unavailable`), but a blank auth key has no safe degraded mode — silently disabling the gate is worse than refusing to start.
- **Swagger stays open** in Development — `UseSwagger`/`UseSwaggerUI` keep their existing position before `UseAuthentication`/`UseAuthorization` in the pipeline, so Development-only doc browsing isn't gated. Swagger is unreachable outside Development regardless.
- **401 response body** matches this API's existing error-shape convention (`{ "error": "..." }`) rather than RFC 7807 ProblemDetails, consistent with every other error response in this API.
- **Key comparison** uses `CryptographicOperations.FixedTimeEquals` rather than a plain string comparison, defending against a timing side-channel on the key check itself. Outside what this section's stated threat model (passive sniffing) discusses, but kept deliberately: it's a same-shape swap for `==` at a single call site — no new config, no new public surface — so the near-zero cost outweighs it being technically broader than the documented threat model.

**Deployment scope constraint (added 2026-07-06):** An API key sent over
plaintext HTTP is a plaintext bearer credential — it's only as safe as the
transmission channel. MVP is scoped to **localhost / single-machine use
only**; there is no "trusted network" middle ground (an office LAN still
means the key is sniffable by any other device sharing that network, so it
doesn't get a pass just because the people on it are known/trusted). Anyone
who needs to demo across machines should tunnel to localhost (e.g. SSH
tunnel) or screen-share rather than exposing the API directly.
**TLS trigger:** the moment this needs to be reachable from a second machine
over a real network, add a TLS-terminating reverse proxy (Caddy is the
lowest-friction option — one extra docker-compose service, automatic
cert via Let's Encrypt) in front of the API. This is a deployment/infra
change, not a code change — no application-layer work needed when the
trigger hits. → **resolved (2026-08-25):** implemented per
`docs/mvp-3rdparty-readiness-design.md` §2 — `Caddyfile`, `client/Dockerfile`
(multi-stage build → `caddy:2.11.4-alpine`), and a `caddy` service in
`docker-compose.yml` fronting the API and SPA, with `api`'s and `mongodb`'s
direct port mappings removed so TLS is enforced rather than optional.
HTTP-01 only; DNS-01 and airgapped customers remain deferred, see the EC2
audit and TLS/domain design review below for the full reasoning trail.

**Post-merge fix (2026-08-25):** independent code review found the
`SITE_DOMAIN`-unset fallback above was non-functional as shipped — not
merely untested, actually broken on the documented zero-config default path.
`docker-compose.yml`'s `environment: SITE_DOMAIN: ${SITE_DOMAIN}` passed an
*explicit empty string* into the `caddy` container when `.env` omitted the
variable, but the Caddyfile's `{$SITE_DOMAIN:localhost}` placeholder only
applies its default when the variable is truly absent from the process
environment — not when it's present-but-empty. An empty site-address label
made Caddy misparse the entire Caddyfile as a global-options block (`encode`,
`handle_path`, etc. aren't valid global options), which failed config
adaptation and crash-looped the container under `restart: unless-stopped` —
with no direct-port fallback left, since this same item removed `api`'s
`5000:8080` mapping. Reproduced live via `docker compose up` with
`SITE_DOMAIN` unset; confirmed fixed the same way. Fix: moved the default to
the Compose layer, `SITE_DOMAIN: ${SITE_DOMAIN:-localhost}`, since Compose is
the layer that actually observes "unset" — the Caddyfile's own placeholder
default is now unreachable in practice but left in place as harmless
defense-in-depth. Also added a `healthcheck:` on `caddy` (Caddy's admin API
at `http://127.0.0.1:2019/config/` — deliberately `127.0.0.1`, not
`localhost`: Alpine's musl resolver tries `::1` first, and Caddy's admin
listener is IPv4-only, so `localhost` resolves but connects nowhere and the
healthcheck fails even when Caddy is fine), and replaced
`ci.yml`'s `docker build`-only step with a live smoke test that brings the
full stack up with `SITE_DOMAIN` unset and asserts on the healthcheck plus a
real HTTPS request — see `docs/mvp-3rdparty-readiness-design.md` §2 for the
updated CI description. This class of bug now fails CI instead of only
surfacing at EC2 deploy time.

**Known doc gaps at merge (2026-08-26):** `design_document.md` §3's
locked-decisions table (`Deployment scope — MVP: Localhost / single-machine
only, no TLS`) and §8's own separate `### Base URL` (`http://localhost:5000`)
were not updated when this item shipped — only §2's diagram and
`api-spec.md`'s Base URL were, per the design doc's explicit "Docs to
update" list. Both are now stale/contradictory and should be fixed in a
follow-up, not silently left. Same issue in `README.md`: the Run section and
all curl examples still assume `:5000` is reachable directly, which is only
true with `docker-compose.override.yml` in place post this change — the
quickstart path is broken as written for anyone not using the override file.
→ **resolved (2026-08-26):** `design_document.md` §3/§8 now match §2 and
`api-spec.md`; README's Run section documents both paths (Caddy/TLS default,
override file for direct `:5000`) and its project-structure tree lists the
new root-level files.

**Override-file mechanism (2026-08-26):**
`docker-compose.override.yml.example` disables `caddy` locally via an unused
Compose `profiles` entry (`profiles: [disabled]`), not by deleting the
service — Compose's file-merge model has no supported way to remove a whole
service key from a base file. Chosen over alternatives (e.g.
`deploy.replicas: 0`) as the more standard, widely-documented technique. The
example also ships a commented-out Mongo port-restoration block (added per
explicit request, beyond the original design doc's literal scope). →
**verified end-to-end (2026-08-26):** copied to `docker-compose.override.yml`
and ran `docker compose up` — `caddy` correctly did not start
(`docker compose config --services` lists only `mongodb`/`seq`/`api`), `api`
came up with `5000:8080` published and answered a real request
(`GET /incidents` → `200`), and `mongodb` stayed unpublished by default
(connection refused on `27017`). Re-tested with the Mongo block uncommented:
`27017:27017` published and reachable. Both paths confirmed working as
documented.

**CI blast radius (2026-08-26):** the `caddy-validate` job added by the
post-merge fix above ran a full live-stack `docker compose up` on every push
to every branch, with no path filter — heavier and more flake-prone than the
existing `test` job's explicit avoidance of live MongoDB, and capable of
failing on unrelated backend/frontend-only pushes. → **resolved
(2026-08-26):** `docker compose config` (cheap, no containers) stays on
every push in `ci.yml`; the live-stack smoke test moved to its own
`.github/workflows/caddy-smoke.yml`, triggered only on `pull_request` into
`main` and only when Caddy/compose-relevant paths change (`Caddyfile`,
`client/Dockerfile`, `docker-compose.yml`, `docker-compose.override.yml.example`,
the smoke-test workflow file itself). Catches the same bug class pre-merge
without paying full-stack boot time on every commit to every branch.

**EC2 audit and TLS/domain design review (added 2026-08-20, ahead of the 3rd-Party
Readiness stage's Caddy/TLS item):**

*EC2 deployment audit* — reviewed `.github/workflows/deploy.yml`, `docker-compose.yml`,
and commit history for the live demo instance: two containers (`mongo:7.0`, `27017:27017`
published, no auth; the API, `5000:8080` published), both `restart: unless-stopped`;
deploy is GitHub Actions SSH-and-rebuild (`git pull && docker compose up -d --build`) on
push to `main` or manual `workflow_dispatch`. This is the author's personal dev/demo/
portfolio EC2 instance, explicitly not the product's real deployment model (see README) —
the product ships self-hosted at the customer's own site via this same
`docker-compose.yml`. Confirms the TLS trigger above is real and current, not stale: the
API-key-over-plaintext-HTTP gap this section already describes is live on that instance
today.

*Pull-connector flow, re-confirmed against `api-spec.md` §8* (ahead of adding a second
connector type): `POST /incidents/reconstruct/pull` takes a window
(`window.start`/`window.end`, both required, not a single timestamp or "since last pull"
cursor); `connector.type` is a per-request field, not an ambient server-side setting; it's
a write operation — pulls, ingests (dedup included), reconstructs, sanitizes,
conditionally calls the AI layer, and persists an incident record, never a stateless read;
one response bundles both `timeline[]` and `ai` together.

*Why TLS is needed, and how often:* "trusted network" is not a carve-out — a customer's
own internal office LAN counts as cross-machine access, same as the open internet (per the
deployment scope constraint above). So the trigger isn't a rare edge case: any engineer
calling the API from a laptop, rather than from the host itself, hits it — the normal
shape of real usage, not a corner case to defer.

*Where a domain fits into Caddy's automatic HTTPS:* Caddy's Let's Encrypt automation needs
a domain, not a bare IP. Two ACME challenge types matter — **HTTP-01** (server itself
publicly reachable on port 80 at the domain's resolved address, at issuance time; fits the
EC2 demo box, and any customer install with inbound reachability, with zero extra setup)
and **DNS-01** (only needs the ability to publish a TXT record, no inbound reachability
required; fits a client install with outbound internet + DNS control but no public inbound
access, e.g. behind a corporate firewall). Airgapped customers are the one case neither
challenge type covers — no internet path in or out means neither ACME flow can complete;
would require Caddy's internal-CA mode plus manually distributing/trusting a root cert on
every calling machine.

**A real complexity DNS-01 introduces, not silently assumed solved:** Caddy's official
Docker image only ships HTTP-01/TLS-ALPN-01 out of the box. DNS-01 requires a
DNS-provider-specific ACME plugin (e.g. `caddy-dns/cloudflare`, `caddy-dns/route53`),
meaning a custom Caddy image via `xcaddy` per provider — different customers using
different DNS providers would each need their own build. So DNS-01 is not a single
generic mechanism the way HTTP-01 is — it's a real per-customer customization point.
**Decision:** build against HTTP-01 only for the 3rd-Party Readiness stage's Caddy/TLS
item; DNS-01 stays a documented, deferred extension point, solved per-DNS-provider only if
and when a real customer needs it.

**MVP scope decision:** design assumption is that the customer network has outbound
internet access and control of at least one domain (public-facing, or internal-only, as
long as the host is reachable from wherever the ACME challenge validates from) — a low,
realistic bar, distinct from "the server must be publicly reachable on the internet."
**Explicitly out of scope, same treatment as the JWT/Azure deferrals above:**
- Fully airgapped customers.
- Customers with no domain/DNS control whatsoever.
- DNS-01 support for customers without inbound reachability.

**Local / pre-DNS testing strategy:** local dev on a developer's own machine is unaffected
either way — `localhost:5000` is already within the safe auth scope above; Caddy should be
optional there (e.g. a Compose profile/override), not forced into every `docker-compose up`.
Testing a real deployment box before a domain is pointed at it: staged options, increasing
fidelity — skip Caddy entirely (validates the deploy pipeline only) → Caddy's `tls internal`
directive (self-signed via Caddy's own internal CA, works against a bare IP, no
domain/internet needed, proves the reverse-proxy wiring itself) → a free wildcard-IP domain
like `nip.io` (a real public domain with zero registration, exercises the actual Let's
Encrypt HTTP-01 flow end-to-end — the closest dry run to the real client-install path) →
the real domain.

---

### 5. Azure Deployment Support
**Current decision:** Docker / docker-compose self-hosted first. No vendor lock-in.
**Add at:** Scaling phase (Azure Container Apps or AKS).
**Note:** MongoDB Atlas and Qdrant Cloud both have free tiers if managed hosting is needed before then.

---

### 6. Connector Expansion — Full Candidate Landscape (Post-MVP, Priority Order Undecided)
**Action at:** Scaling Phase 1+ — **which connector comes after File is deliberately left undecided.** ICP analysis got the MVP picks (Mongo + File) right, but which connector matters most *next* should be informed by real design-partner usage once the MVP ships, not decided speculatively now. This entry is reference material for that future decision, not a commitment.

**Why Elasticsearch and SQL Server were both considered and moved out of MVP:** Elasticsearch requires a team to already run a dedicated log-aggregation stack — heavier infra than the "no mature observability" ICP typically has. SQL Server is the better long-term ICP fit (many teams already log to a plain database table via NLog/Serilog database targets) and was the closest call, but was cut for MVP because (a) File already stress-tests the shared connector machinery (mapping profiles, `ConnectorException` hierarchy, window-filter contract) in a materially different way than Mongo — read-and-filter with no query engine, vs. Mongo's native queries — so genericity is reasonably proven with two connectors, and (b) per the "cost drops after connector #3" principle, deferring SQL Server costs little since Mongo + File will already have built the machinery it needs.

**Full candidate landscape, grouped by ICP fit and architectural cost:**

**Tier 1 — strong ICP fit, low-to-medium cost:**
- **SQL Server** — Serilog `MSSqlServer` sink, NLog database target, custom log tables are extremely common in this segment. Closest call for MVP inclusion; likely first pick once real usage data exists, but not committed.
- **Windows Event Log** — on-brand for .NET/Windows shops, but a live `EventLogReader` connector requires a Windows host, conflicting with the Linux Docker deployment. Should be a **File-connector format** (parsing exported `.evtx` files) rather than a separate live connector, if ever added.

**Tier 2 — queue infrastructure, matches the product brief's named stack (Azure Service Bus, RabbitMQ, NServiceBus):**
- **NServiceBus ServiceControl** — exposes error-queue/audit data via HTTP API. Unlike raw RabbitMQ, ServiceControl is *built* to retain audit/error history, so it doesn't have the staleness problem below. Niche, but teams that have it match the ICP precisely — likely the best queue-related pick when it's time to add one, and effectively supersedes the need for a custom `RabbitMQPoller` for NServiceBus users specifically.
- **RabbitMQ Management API** — exposes queue depth, consumer counts, connection churn. **Correction to an earlier framing:** this is not "clean window semantics" — the Management API's built-in stats retention is a short rolling window (minutes, not days), so it's usable for very recent incidents only, not general retrospective investigation. Real historical queue-depth tracking would still need a dedicated poller/producer (see below), not an `IEventSourceConnector`.
- **Azure Service Bus** — queue depth via Azure Monitor metrics API. Requires Entra ID auth. Parked alongside other Azure-specific work — the product is deliberately avoiding Azure-dependent connectors early to keep the barrier to entry low for a broad audience.

**Tier 3 — existing observability tools, weaker ICP fit but real market pull:**
- **Seq** — disproportionately popular in exactly this segment (small .NET teams, Serilog users, free single-user tier). Clean HTTP API. Likely a strong early Scaling Phase 1 pick alongside SQL Server. **→ resolved, implemented:** built ahead of File as the second connector, per explicit direction during the 3rd-Party Readiness stage rather than this tier's original ordering — see `docs/mvp-3rdparty-readiness-design.md` §1 and `mvp-3rdparty-readiness-sequencing.md`.
- **Elasticsearch** — real prod log store fit, but heavier infra commitment than the ICP typically has (see above). Deferred.
- **Application Insights / Azure Log Analytics (KQL)** — strong .NET affinity and genuinely good technical fit (real time-indexed store), but requires Azure auth — parked alongside Azure Service Bus for the same reason.
- **Loki/Grafana** — fine API (LogQL range queries), but teams running Loki typically already have Grafana dashboards, i.e. more observability sophistication than the ICP usually has. Weakest fit in this tier.

**Tier 4 — deployment signal sources (the `deployment` source currently arrives only by push):**
- **GitHub Actions API** — workflow runs in a time window map directly to `deploy_start`/`deploy_complete`. Cheap, high demo value, broadest non-Azure reach — the pick if only one deployment-signal connector gets built.
- **Azure DevOps Pipelines API** — same idea, common in .NET enterprises, lower priority than GitHub Actions for reach.
- **Octopus Deploy API** — smaller market, but pure deployment semantics, trivial mapping.

**Cross-cutting notes carried forward from this analysis:**
- Every connector after Mongo + File reuses the same shared machinery (mapping profiles, `ConnectorException` hierarchy, window-filter contract) — marginal cost drops sharply once that exists.
- The `connector.type` enum on `POST /incidents/reconstruct/pull` grows with each addition, but the endpoint itself never changes — the property the design document promised.

**Mongo connector — known limitations, gated to Feature 8b:** The MVP MongoDB connector's
`IdentityEventMapper` assumes the source collection's documents already match `IngestEventDto`'s
field names, and that `timestamp` is stored as a native BSON date (a string-typed timestamp
silently matches zero documents in the window-filter query — no error, just wrong results).
Both hold by construction for the MVP demo (a separate MongoDB instance, hand-seeded to match
the expected shape) but not for an arbitrary real external source. Before File (8b) — or any
future use of the Mongo connector against real, uncontrolled data — resolve:
- A real field-mapping mechanism ("mapping profiles"), since File's sources (Serilog/NLog JSON
  layouts, exported DB tables, etc.) won't share field names with each other, let alone with
  `IngestEventDto`. The mapper should also fail loudly on a schema mismatch rather than
  silently defaulting to empty strings.
- Whether `IConnectorEventMapper` needs per-source-shape keying (not just per-connector-type —
  a single connector type like File may need several mapping profiles simultaneously).
- Whether the BSON-date assumption still matters once there's a second connector to compare
  against, or whether Mongo stays demo-only permanently.
- The connector also lowercases the `services` filter before querying
  (`services.Select(s => s.ToLowerInvariant())`), silently assuming the source collection's
  `service` field is already lowercase — a differently-cased value (e.g. `"Payment-API"`)
  matches zero documents, no error or warning, the same silent-empty-result failure mode as
  the BSON-date assumption above.

---

### 7. Queue as Third Source — Deferred Post-MVP
**Action at:** Alongside whichever real queue connector eventually ships (RabbitMQ Management API or NServiceBus ServiceControl — see Parked Item 6), not before.
**Why it's parked, not scheduled for MVP:** Originally planned as MVP Feature 7, cut because no real queue-data producer exists at MVP either way — both candidate connectors are themselves deferred, so adding the `queue` source enum now would have nothing real feeding it. The flagship demo scenario doesn't need it: the seed dataset's queue-depth-spike event already tells the deploy → spike → cascade → recovery story tagged as `source: "logs"`. When it lands, `queue` events represent discrete error/poison-message occurrences, not a depth metric — see `design_document.md` §5 for the schema semantics already worked out.

---

### 8. Proactive Incident Detection ("Candidate Detection") — Deferred, APM-Adjacent
**Action at:** Not scheduled — explicitly out of scope unless a deliberate product pivot toward APM/monitoring
**Distinct from:** Event-level anomaly flagging (Scaling Phase 1, Feature 17), which flags individual events as statistically unusual. Candidate detection means proactively noticing that a *cluster* of recent activity across services looks like an emerging incident — "something looks wrong, here's a candidate window" — without a human already suspecting something and providing a window.

**What it would require, if pursued:**
- A paradigm shift from request-triggered reconstruction to a continuously-running background process (a periodic batch job scanning a rolling window is the natural fit — not full event streaming).
- Correlation logic can reuse the existing dual-mode confidence-gate thresholds (1+ deployment event, 15+ events, 2+ sources, 30-minute correlation window) as the candidate trigger — running the same rule set proactively instead of only at reconstruct time.
- Should **not** auto-create real incident records — needs a separate, lightweight "candidate suggestion" surface (e.g. `GET /incidents/candidates`) so the existing incident lifecycle invariant (incidents are created only via explicit reconstruct) stays intact.
- Needs a delivery/notification mechanism (webhook, email, Slack) — detection without a way for a human to learn about it isn't useful in practice. Net-new integration surface, not currently scoped anywhere.

**Product/strategic note:** This capability sits squarely in APM/monitoring territory (Datadog, New Relic, Grafana) — a far more crowded market than "reconstruction/analysis once an incident is already suspected," which is the differentiated niche the product brief targets (teams *without* full APM platforms). Revisit only as a deliberate expansion of positioning, not as an incidental consequence of reusing existing threshold logic.

---

### 9. Shared Integration Test Harness — Not Yet Built
**Action at:** Before the next connector after Mongo (File, per the MVP plan), or whenever that connector's integration tests are written — whichever comes first.
**Current state:** `design_document.md` §10/§13 plans a shared `IncidentTimeline.IntegrationTests` project (docker-compose Mongo, base fixtures) that doesn't exist anywhere in the repo yet. The Mongo connector's integration tests (`tests/IncidentTimeline.Connectors.Tests/MongoDbEventSourceConnectorIntegrationTests.cs`, added in PR #10) instead build their own ad hoc `MongoClient` + env-var (`MONGO_CONNECTOR_TEST_CONNECTION_STRING`) scaffolding directly inside that test project, rather than waiting on the shared harness.
**Why it matters:** If File's integration tests are written before the shared harness exists, the ad hoc pattern gets repeated a second time, making it harder to justify retrofitting later ("it works fine as-is twice"). Flagging now so the decision — repeat the ad hoc pattern again, or build the shared harness first — is made deliberately rather than by default a third time.

---

### 10. PII Scrubbing — Category Landscape (`ISanitizationService`, MVP feature 9)
**Action at:** Implemented at MVP (see Locked Decisions). This entry is reference material
for the categories considered and deferred, same pattern as Parked Item 6's connector landscape.

**Implemented at MVP:** email addresses, phone numbers, IP addresses (all three carried over
from the POC stub's detection-only regexes, now actually redacted), plus **secrets/tokens**
(`Bearer` tokens, `key=`/`token=`/`secret=`/`password=`-style assignments, and known credential
prefixes like `AKIA`/`sk_live_`/`sk_test_`/`gh[pousr]_`). Secrets/tokens was added beyond the
original 3-category stub scope because backend service-log error messages and stack traces are
a more realistic leak vector for this system than phone numbers, and the regex-per-category
design (one `GeneratedRegex` + placeholder + log call) makes each additional category cheap —
this one was cheap enough to include now rather than defer.

**Considered and deferred — not cheap enough to add now:**
- **SSN / credit-card number patterns** — real false-positive risk against order IDs,
  timestamps, and other numeric log content without careful tuning. Unlike the 4 implemented
  categories, a naive regex here would misfire often enough to need real validation work
  (checksum digits, context heuristics), not a copy-paste addition.
- **Internal hostname redaction** — no well-defined regex shape to key off (unlike email/IP/
  secrets, which have recognizable formats). Would need a configured list of internal domain
  suffixes or naming conventions to match against, which doesn't exist yet.
- **Generic user-identifier redaction** — same problem as hostnames: no structural pattern to
  detect a "user identifier" in arbitrary log text without false-positiving on service names,
  event types, or other legitimate short tokens.

**Known limitation — bare `token=`/`secret=`-style words over-redact regardless of context:**
The secret/token pattern requires a word boundary before its trigger word, so compound
identifiers like `cache_key=`/`sort_key=`/`correlation_token=` are safe — the underscore before
the trigger word blocks the boundary, and there's no bare `key` alternative in the pattern (only
`api_key`/`access_token` compounds). But a **bare**, whitespace-or-line-start-preceded
`token=`/`secret=`/`password=`/`passwd=`/`pwd=` still matches unconditionally — including
legitimate non-credential values like pagination/continuation tokens (e.g. `"Continuation
token=abc123xyz for next page"`, common in S3/Kafka-style logs) or idempotency tokens. Pinned
down with tests (`Sanitize_BareTokenInBenignPaginationContext_IsStillRedacted`,
`Sanitize_BareTokenInIdempotencyContext_IsStillRedacted`,
`Sanitize_CompoundIdentifierWithKeySuffix_IsNotRedacted` in
`tests/IncidentTimeline.Sanitization.Tests/SanitizationServiceTests.cs`) rather than fixed —
narrowing the pattern to require a credential-associated qualifier (e.g. `auth_token`/
`session_token` instead of bare `token`) is a real design change, not a copy-paste fix, and is
left for a future pass if it proves to matter against real log data.

**Coverage gap found and closed during review:** the initial test pass exercised the generic
`key=`/`token=` assignment branch and the `Bearer` branch, but the three explicit credential-
prefix alternatives (`AKIA[0-9A-Z]{16}`, `sk_(live|test)_...`, `gh[pousr]_...`) and the `{8,}`
length threshold on the generic branch had zero test coverage — the regex existed but was never
actually exercised. Closed with `Sanitize_AwsAccessKeyId_IsRedacted`,
`Sanitize_StripeTestSecretKey_IsRedacted`, `Sanitize_GitHubPersonalAccessToken_IsRedacted`,
`Sanitize_SecretValueBelowLengthThreshold_IsNotRedacted`, and
`Sanitize_SecretValueAtLengthThreshold_IsRedacted`. The length thresholds themselves (8/10/16/
10/20 chars per sub-pattern) remain heuristic and unvalidated against a real credential corpus —
tests confirm the code does what was written, not that the thresholds are the right ones.

**Completeness gap found and closed:** the secret/token value charset (`[A-Za-z0-9\-_\.]`) only
covered the base64url alphabet, not standard base64, which also uses `+`, `/`, and `=` padding.
A `+` within the first 8 required characters made the whole match fail (the entire secret leaked
unredacted); a `+` after 8+ valid characters truncated the match at that point (only the prefix
got redacted, the rest leaked in plaintext). Widened the charset to
`[A-Za-z0-9\-_\.+/=]` in both the generic assignment branch and the `Bearer` branch. Two
non-obvious consequences of that widening, both handled deliberately rather than left as new
bugs:
- The `Bearer` branch's trailing `\b` had to be **removed**. `\b` requires a `\w`/`\W`
  transition; since `+`/`/`/`=` are non-word characters, keeping the anchor would make the
  engine backtrack past legitimate trailing base64 padding (e.g. `"=="`) hunting for a boundary —
  reintroducing the exact truncation bug this fix closes, just relocated to the Bearer branch. A
  side effect: a Bearer token immediately followed by sentence-ending punctuation with no space
  (e.g. `"...Bearer abc123XYZ."` — no space before the period) will now have that trailing
  character swallowed into the redaction. Low severity (cosmetic — a period disappearing into
  `[REDACTED_SECRET]`), not tested, judged not worth the added pattern complexity to avoid.
- The generic assignment branch gained a `(?!/)` guard immediately after the separator. Without
  it, widening the charset to include `/` would make `"token=/api/v2/refresh"` (a URL/callback
  path, not a secret) match too — a real, plausible false-positive class (redirect URLs,
  callback endpoints, refresh paths logged near the word "token"). Chose to exclude values
  starting with `/` rather than accept that false-positive surface; the tradeoff is a base64
  value that coincidentally starts with `/` won't be caught. Pinned down with
  `Sanitize_TokenFollowedByUrlPath_IsNotRedacted`. Note: the guard only excludes a leading
  `/` — a value starting with `.` (e.g. `token=./config`) or `-` (e.g. `token=--verbose`)
  could hit the same false-positive class but isn't excluded; left alone since it wasn't part
  of the reported gap.

Closed with `Sanitize_Base64SecretWithPlusInFirstEightChars_IsFullyRedacted`,
`Sanitize_Base64SecretWithPlusAfterEightValidChars_IsFullyRedacted`,
`Sanitize_SecretWithBase64Padding_IsFullyRedacted`,
`Sanitize_BearerTokenWithBase64Padding_IsFullyRedacted`, and
`Sanitize_TokenFollowedByUrlPath_IsNotRedacted`.

**Why this matters:** `docs/architecture.md` and `docs/architecture.html` independently described
MVP sanitization as covering "service credentials, user identifiers, internal hostnames, and
regulated data fields" — broader than `design_document.md` ever specified. Both were corrected
to list the 4 categories actually implemented (see item **R** above) rather than silently
narrowing scope without a record of what was considered.

---

## ✅ Locked Decisions

| Decision | Choice | Rationale |
|----------|--------|-----------|
| Backend | ASP.NET Core (.NET) | Primary stack, REST API + pipeline |
| Operational DB | MongoDB Community (Docker) | Free, self-hosted, document model fits event storage |
| Vector DB | Qdrant (Docker) | Free, self-hosted, purpose-built, Python-native SDK for future extraction |
| AI Provider | Anthropic SDK — Claude Sonnet 5 | Bounded structured-generation task over a small ordered timeline; near-Opus quality at much lower cost; swappable to Opus with a one-class change behind IIncidentAIService |
| Deployment | Docker / docker-compose | Self-hosted, no vendor lock-in |
| Auth (MVP) | API key | Sufficient threat model at MVP, YAGNI on JWT |
| Frontend | React — not Blazor | More marketable than Blazor. Read-only v1 (`client/`) shipped 2026-08-25 via the 3rd-Party Readiness stage, pulled forward from its originally-planned Scaling Phase 1 slot; severity/notes editing and the reconstruct form are still deferred there. |
| POC sources | Logs + Deployment events | Most common incident trigger pair |
| MVP sources | Logs + Deployment only — queue deferred post-MVP (see Parked Item 7) | No real queue-data producer exists at MVP; demo narrative already works with the spike tagged as `logs` |
| MVP pull connectors | MongoDB only (architecture proof via a separate, hand-seeded instance — not a live customer integration). File/directory connector deferred to immediately post-MVP. | Push-only isn't practical for real teams, but a live external Mongo integration requires the client to grant DB credentials/network access — too high a trust barrier for a first pull-connector demo. A self-controlled second instance proves the `IEventSourceConnector` abstraction without that barrier; File (the lower-friction, no-live-infra option) becomes the first real customer-facing connector, built right after MVP ships. |
| Pull connector persistence | Pulled events written through the normal ingestion pipeline (dedup included) before reconstruction | Preserves the re-query-by-window invariant identically for push and pull |
| Reconstruct window field names | `window.start`/`window.end` (not `from`/`to`) | Fixed 2026-07-08 — `ReconstructWindowDto` previously serialized as `from`/`to` with no `JsonPropertyName`, contradicting the documented API contract for both push and pull endpoints. No known external consumers at this stage. |
| Reconstruct incidentId-not-found → 404 | Both `POST /incidents/reconstruct` and `/reconstruct/pull` return 404 when a supplied `incidentId` doesn't match an existing incident; never silently mint a record under the caller-supplied ID | Restored 2026-07-08 — an earlier pass in the same PR had removed the 404 (docs edited to match "always upserts" behavior instead of fixing it) without a recorded rationale. A second review flagged that as a real correctness gap, not just a doc nit — a caller-chosen ID string shouldn't be able to create a phantom incident record. `ReconstructionService.ReconstructAsync` now checks existence via `IIncidentRepository.GetByIncidentIdAsync` up front and returns `null` (mapped to 404 in `IncidentsController`) before doing any window/event work, consistent with how `GetIncidentAsync` already signals "not found." |
| Incident context retrieval (MVP) | `IIncidentContextRetriever` — static curated corpus, no vector DB | Architecture seam for RAG without Qdrant/embedding infra at MVP; swaps to vector search at Scaling Phase 1 with no call-site changes |
| Reference-incident context scope | Retrieved and echoed on `AIResult` only within the confident-mode analysis attempt (both success and the resulting `unavailable` failure) — never for humble-mode results | Avoids paying for context retrieval (free at MVP, a real Qdrant call at Scaling Phase 1) on thin-signal incidents that resolve to humble mode anyway; keeps humble mode's "never guess" behavior free of unrigorous precedent-based hints |
| LLM call location | .NET (not Python microservice) | YAGNI — extract to Python at Scaling Phase 2 |
| Anthropic API key config | Never in `appsettings.json` — `dotnet user-secrets` (Development) / `Anthropic__ApiKey` env var (other environments) | Deliberate deviation from this repo's usual plaintext-`appsettings.json` config norm (fine for the local Mongo connection string; not fine for a real, billable external secret). See `CLAUDE.md`'s Locked Decisions table. |
| Timeline storage | Never embedded in incident document | Assembled at query time from events collection — avoids 16MB limit |
| Event-to-incident relationship | Re-query by window at read time | Events immutable, window mutable, no stale tags |
| Deduplication ownership | Ingestion only — unique compound index | Normalization owns no dedup logic |

---

## ⚠️ Schema Rules — Do Not Violate

### `message` field
Must be a human-readable summary only — not a raw stack trace or extended
error dump. The `message` field is part of the deduplication index (unique
compound index on `{ timestamp, source, service, message }`). MongoDB 7.0
(pinned in `docker-compose.yml`) removed the historical ~1024-byte hard
index-key-length limit in 4.4+, so an oversized `message` indexes and dedups
normally today rather than hitting a DB-level failure — the original risk
this rule described (pre-4.4 MongoDB silently excluding an oversized key
from the unique index, letting a genuine duplicate slip past dedup
undetected) doesn't apply to the version this project runs, but keep
`message` short anyway: oversized index keys still bloat the index and hurt
comparison performance, and nothing in the ingestion code enforces a length
cap either way (see item **W**). If extended detail (stack traces, raw
payloads) is needed, store it in a separate optional `detail` field — not in
`message`.

### `incidentId` on events
Events never carry an `incidentId` field. The relationship between an event
and an incident is the reconstruction window query. Events are immutable
once ingested.

### `anomaly` at ingestion
Never a required field. Optional at ingestion, present in seed data for test
assertions only. Unreliable (always false for non-seed events) until Scaling
Phase 1 adds rule-based detection.

---

## 🔧 Confident Mode Rules (all configurable via env/config)

**Live and enforced as of Feature 11 (item X)** — see `ConfidentModeGateSettings`
(config section `ConfidentModeGate`), evaluated by
`ReconstructionService.EvaluateConfidentModeGate`.

| Rule | Default Value |
|------|--------------|
| Minimum deployment events in window | 1 |
| Correlation window | 30 minutes |
| Minimum event count | 15 |
| Minimum source diversity | 2 sources |

All conditions must be met for confident mode. Any failure → humble mode.

**Humble mode behaviour:** AI explicitly states what is missing and surfaces the most anomalous event. Never guesses.

---

## 🧪 Tests to Add Later
> Known test-coverage gaps, tracked deliberately rather than closed silently.
> Each entry names the exact missing case and why existing tests don't already cover it.

- [ ] `PullReconstructionService` has no test proving it propagates
  `MaxItemsExceededException` unchanged from `ingestionService.IngestAsync`. This matters
  because `PullReconstructionServiceTests.cs` already has an established pattern for exactly
  this — `ReconstructFromConnectorAsync_InvalidTimestampFromIngestion_PropagatesUnchanged` and
  `..._InvalidSourceFromIngestion_PropagatesUnchanged` both test that ingestion-thrown
  exceptions surface unmodified through this service. `MaxItemsExceededException` is thrown
  from the identical call site (`PullReconstructionService.cs:33`) but has no analogous test.
  `IncidentsControllerTests.ReconstructFromConnector_MaxItemsExceeded_Returns413` doesn't
  substitute for this — it mocks `IPullReconstructionService` directly, so it only proves the
  controller's catch-mapping, not that the service layer actually lets the exception through
  untouched.
- [ ] React SPA (`client/`): beyond item AH's stale-fetch-race test, three more real gaps
  in the current 28-test suite — `apiFetch`'s no-stored-key branch (only reachable if
  `RequireApiKey` is bypassed, e.g. cross-tab sessionStorage clearing), the `204`-response
  branch (currently dead code, no v1 caller triggers it), and LoginPage's double-submit
  path (button disables on `submitting`, but no debounce/cancellation on the underlying
  `validateApiKey` call).
- [ ] `client/`'s `IncidentDetailPage` side-by-side layout
  (`.detail-layout`, added in `feature/detail-page-polish`) has no test —
  visual or behavioral — covering the sticky AI panel against content
  length extremes: a much longer AI summary/reference-incident list than
  the timeline (panel could grow past the timeline's bottom, defeating the
  "stays visible while scrolling" intent), or a very narrow real-mobile
  viewport (<500px, never checked — only 600–700px was). No automated
  visual-regression coverage exists for this area at all; a future
  unrelated `index.css` change could regress font sizes or the grid
  breakpoint silently.

---

## 🗓 Stage Summary

| Stage | Focus | Duration |
|-------|-------|----------|
| POC | Ingest → normalize → reconstruct → REST API. 2 sources. No AI, no auth. | 2 weeks |
| MVP | Pull connector (MongoDB, architecture-proof demo via a separate hand-seeded instance), AI layer (Sonnet 5, static context retriever — implemented, Feature 10b), dual-mode gate — implemented, Feature 11, sanitization, API key auth — implemented, Feature 13. File connector and queue source deferred post-MVP. | 2 weeks |
| 3rd-Party Readiness (current) | Seq connector, Caddy/TLS reverse proxy, React SPA (pulled forward from Scaling 1), RAG (Qdrant+Voyage, pulled forward from Post-MVP) — see `docs/mvp-3rdparty-readiness-design.md`/`sequencing.md`. | ~7–8d (v1, trimmed) |
| Post-MVP | File/directory connector + real mapping-profile layer — priority/timing vs. other Tier candidates undecided (Parked Item 6). | TBD |
| Scaling 1 | Remaining items: rule-based anomaly detection. React dashboard delivered early via the 3rd-Party Readiness stage's React SPA. | 2 weeks |
| Scaling 2+ | Python microservice extraction, fine-tuned model, Azure deployment | TBD |
