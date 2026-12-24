# Incident Timeline System — Design Document

> Single consolidated reference. Covers all architectural decisions, schemas,
> API contract, and build stages agreed before POC implementation began.
> Generated from design session. Update dev_notes.md for ongoing decisions.

---

## 1. Problem and purpose

During a production incident, DevOps engineers waste significant time manually
stitching together logs from disparate systems to understand what happened and
in what order. This is the default experience for small-to-mid .NET teams
without a mature observability stack.

The system solves one problem: reconstruct a clear, chronological incident
story from scattered signals — replacing manual multi-system log-hunting with
a single auditable timeline.

**Core metric:** Time to Root Cause (TTRC).

**Target audience:** Small-to-mid .NET engineering teams managing production
environments without full APM platforms, using Azure Service Bus, RabbitMQ,
or NServiceBus as queue infrastructure.

---

## 2. Architecture overview

```
                    Caddy (TLS-terminating reverse proxy, :80/:443)
                    ├── /api/*  ──▶ api:8080 (reverse proxy, path stripped)
                    └── /*      ──▶ React SPA static build (/srv, SPA fallback)
                              │
                              ▼
Data Sources
  ├── Logs (push / pull)
  ├── Deployment signals (push / pull)
  └── Queue depth metrics (MVP+ / pull)
          │
          ▼
.NET Backend Pipeline
  ├── Ingestion          — batch POST (push) or IEventSourceConnector (pull)
  ├── Normalization      — UTC, tagging, deduplication at ingestion only
  └── Reconstruction     — sort by window, assemble timeline at query time
          │
          ├──▶ events collection (MongoDB) — immutable, never tagged with incidentId
          └──▶ incidents collection (MongoDB) — mutable, stores metadata + counts only
                    │
                    ▼
             REST API response
             (timeline assembled at query time from events collection)
                    │
                    ▼  (MVP+)
          ┌─────────────────────────┐
          │  AI Layer               │  ← presentation only, never reconstruction
          │  ISanitizationService → │
          │  IIncidentAIService     │
          │  LLM API (Anthropic)    │
          └─────────────────────────┘
```

Caddy is the sole entry point in production — `api` and `mongodb` no longer
publish ports directly (see `docs/mvp-3rdparty-readiness-design.md` §2).
HTTP-01 ACME via Let's Encrypt when `SITE_DOMAIN` is set; falls back to
Caddy's own local/internal cert otherwise. Local dev can bypass Caddy via
`docker-compose.override.yml` (see repo root
`docker-compose.override.yml.example`).

**Hard boundary:** the deterministic pipeline (ingestion → normalization →
reconstruction) is fully rule-based and auditable. Given the same inputs it
always produces the same output. The AI layer sits on top as a presentation
and acceleration layer only — it never participates in reconstruction.

Post-incident reviews require reproducible evidence. The reconstructed
timeline is always that evidence. AI-generated conclusions are clearly marked
in the API response and can be ignored entirely.

---

## 3. Locked technology decisions

| Decision | Choice | Rationale |
|----------|--------|-----------|
| Backend | ASP.NET Core (C# / .NET 10) | Primary stack |
| Operational DB | MongoDB Community (Docker) | Free, self-hosted, document model fits event storage |
| Vector DB | Qdrant (Docker) | Free, self-hosted — Scaling Phase 1 |
| AI provider | Anthropic SDK behind `IIncidentAIService` | Dev velocity, large context window, swappable |
| Deployment | Docker / docker-compose | Self-hosted, no vendor lock-in |
| Auth | API key (`X-Api-Key`) at MVP | YAGNI on JWT until multi-user needed. Implemented as a custom ASP.NET Core `AuthenticationHandler` scheme behind `AddAuthentication`/`AddAuthorization`'s `FallbackPolicy` (not a hand-rolled middleware or per-controller `[Authorize]`), so JWT support is additive — a second scheme — rather than a rewrite. |
| Deployment scope — MVP | TLS via Caddy reverse proxy, `api`/`mongodb` ports closed | Superseded 2026-08-25 by the 3rd-Party Readiness stage's Caddy/TLS item — see `dev_notes.md` Parked Item 4 (resolved) and `docs/mvp-3rdparty-readiness-design.md` §2. API key is no longer transmitted over plaintext HTTP by default; local dev can still opt out via `docker-compose.override.yml`. |
| Frontend | React — not Blazor | More marketable than Blazor. Read-only v1 (`client/`) shipped 2026-08-25 via the 3rd-Party Readiness stage, pulled forward from its originally-planned Scaling Phase 1 slot (Feature 18) — see §11 and `docs/mvp-3rdparty-readiness-design.md` §3. |
| LLM call location | .NET at POC/MVP | Extract to Python microservice at Scaling Phase 2 |
| Ingestion — POC | Push only (HTTP batch POST) | Keeps POC scope contained |
| Ingestion — MVP | Push + pull via `IEventSourceConnector` | Pull connector abstracts source |
| Pull connector — first | MongoDB | Already in stack, natural first connector |
| Reconstruct endpoints | Two separate — push and pull | Different validation concerns |
| Unit testing | xUnit, parallel `*.Tests` project per component | Non-negotiable, no exceptions |
| POC sources | Logs + Deployment | Most common incident trigger pair |
| MVP sources | Logs + Deployment only — queue deferred post-MVP | No real queue-data producer exists at MVP; the demo narrative already works with the spike tagged as `logs` |
| Timeline storage | Never embedded in incident document | Avoids 16MB document limit; assembled at query time |
| Event-to-incident relationship | Re-query by window at read time | Events are immutable; window is mutable; no stale tags |
| Deduplication ownership | Ingestion only — exact match at write time | Normalization owns no dedup logic |

---

## 4. Key interfaces

### IIncidentAIService
Abstracts the LLM provider. Anthropic SDK at POC/MVP. Swapping to OpenAI or
Azure OpenAI is a single class change — no architectural impact.

### IEventSourceConnector
Abstracts pull ingestion sources. Exposes:
```csharp
Task<IReadOnlyList<PulledEvent>> PullEventsAsync(
    TimeWindow window,
    string[]? services,
    string? sourceOverride = null,
    CancellationToken cancellationToken = default);
```
`sourceOverride` lets a request target an alternate collection/source
instead of the connector's configured default (from `connector.collection`
on the request). `cancellationToken` propagates from the HTTP request
pipeline so an in-flight external pull is cancelled if the caller
disconnects, and doubles as the signal a connector uses to distinguish
caller cancellation from its own internal timeout firing.

First implementation: MongoDB connector. Second: Seq, reading from a Seq
instance's Events API over HTTP/JSON (see §8's MVP connector implementations
and `docs/mvp-3rdparty-readiness-design.md` §1 for the full design).
Configuration (connection string/base URL, credentials) from environment
config — never hardcoded. Adding further connector types (Azure Blob,
RabbitMQ) requires no pipeline changes.

### ISanitizationService
A domain service — NOT ASP.NET Core HTTP middleware. Called explicitly in the
reconstruction pipeline immediately before `IIncidentAIService.AnalyzeAsync`.
Operates on typed objects: `ReconstructedTimeline` in, `SanitizedTimeline` out.
The type distinction makes it impossible to accidentally pass an unsanitized
timeline to the LLM — the compiler enforces the sanitization step.

Call sequence at MVP (as of Feature 10b):
```
ReconstructedTimeline timeline  = _reconstructionService.Reconstruct(window);
SanitizedTimeline sanitized     = _sanitizationService.Sanitize(timeline);
AIResult ai                     = await AttemptConfidentAnalysisAsync(sanitized, ct);

// AttemptConfidentAnalysisAsync bundles context retrieval + the AI call into one unit:
private async Task<AIResult> AttemptConfidentAnalysisAsync(SanitizedTimeline sanitized, CancellationToken ct)
{
    IEnumerable<ReferenceIncident> context = await _contextRetriever.GetRelevantContextAsync(sanitized, ct);
    return await _aiService.AnalyzeAsync(sanitized, context, ct);
}
```

**As shipped in Feature 10** (this interface's first real implementation):
`AnalyzeAsync(SanitizedTimeline timeline, CancellationToken ct)` — no
`context` parameter, since `IIncidentContextRetriever` (Feature 10b) was a
separate, not-yet-built feature at that point. Feature 10 also only ever
returned `confident` or `unavailable` mode — the dual-mode gate that produces
`humble` mode was added in Feature 11 (see below and `dev_notes.md` item **X**).

**As shipped in Feature 10b:** `AnalyzeAsync` gained the `context` parameter
shown above: `AnalyzeAsync(SanitizedTimeline timeline, IEnumerable<ReferenceIncident>? context, CancellationToken ct)`.
`context` is nullable — the never-throws guarantee covers a null argument the
same as an empty one (see `dev_notes.md` item **Y**), even though the one
real caller (`AttemptConfidentAnalysisAsync` above) never actually passes null.
Context retrieval and the AI call are deliberately bundled into one private
`AttemptConfidentAnalysisAsync` method in `ReconstructionService`, rather
than two separate call-site steps, so that Feature 11's dual-mode gate could
wrap this single call with its threshold check instead of having to gate
two separate calls (see `dev_notes.md` item **X**). **As of Feature 11,**
`ReconstructAsync` evaluates the gate immediately after sanitization and
only calls `AttemptConfidentAnalysisAsync` when it passes — a thin-signal
timeline gets a `humble`-mode `AIResult` constructed directly in .NET
instead, without ever retrieving context or calling the AI service.
`AIResult` also gained a `ReferenceIncidents` field, echoing back whatever
context was retrieved, populated only within this confident-mode attempt
(both the success path and the `unavailable` failures reached from inside
it) — never on humble-mode results, since humble mode never calls
`AttemptConfidentAnalysisAsync` and therefore never retrieves context in
the first place. This wasn't in the original interface sketch above; it
was added for debugging value — letting an engineer see which past-incident
matches were fed into a given hypothesis, or into a failed attempt.

At POC: passive stub — logs what it would strip, no real scrubbing. Registered
via DI so the interface and call site are real from day one. At MVP: replaced
with a real `SanitizationService` — no call-site changes needed, per the
interface design above. Implementation is regex-based redaction of 4
categories in `message`/`detail`: email addresses, phone numbers, IP
addresses, and secrets/tokens (`Bearer` tokens, `key=`/`token=`/`secret=`/
`password=`-style assignments, common credential prefixes). Each match is
replaced with a category placeholder (e.g. `[REDACTED_EMAIL]`) and logged for
audit purposes. Best-effort, not a completeness guarantee — see
`dev_notes.md` Parked Item 10 for categories considered and deferred (SSN/
credit-card, internal hostnames, generic user identifiers). Only `message`
and `detail` are scanned — `incidentId`, `service`, `source`, `type`, and
`services` are structural/enum-like fields, assumed to never carry PII, and
are passed through unscanned.
Positioned as a product feature — enterprise customers require data residency
guarantees.

### IIncidentContextRetriever
Abstracts retrieval of reference context (similar past incidents) injected
into the LLM prompt alongside the current sanitized timeline. Same
stub-now/full-later pattern as `ISanitizationService`:

```csharp
Task<IEnumerable<ReferenceIncident>> GetRelevantContextAsync(
    SanitizedTimeline timeline, CancellationToken ct = default);
```

**MVP:** `StaticIncidentContextRetriever` — a small hand-curated corpus
(5-6 entries: the seed scenario plus a few summaries informed by public
postmortems), matched heuristically by service/type overlap with the current
timeline. No vector DB, no embeddings.

**Scaling Phase 1:** `VectorIncidentContextRetriever` — swaps in Qdrant-backed
similarity search over embedded past incidents. Pure DI registration swap;
the call site above never changes. The `ReferenceIncident` DTO
(`IncidentId`, `Summary`, `Similarity?`) is deliberately shaped now to already
look like a real matched-incident result, so the Phase 1 swap doesn't also
force a DTO redesign. Getting incidents *into* Qdrant is separate, new
write-path work (Feature 15) — not implied by this interface swap.

**As shipped in Feature 10b:** `StaticIncidentContextRetriever` — the
6-entry corpus (the seed scenario plus 5 other plausible postmortem-style
scenarios spanning several service names and event types) lives embedded
in code as a `private static readonly` array, matching how
`AnthropicIncidentAIService` already embeds its system prompt and JSON
schema as C# constants — no file-loading path, no loader tests. Matching
score is `(serviceOverlap + typeOverlap) / (entry.Services.Length + entry.EventTypes.Length)`,
filtered to `score > 0`, ordered descending, capped at
`StaticContextRetrieverSettings.MaxResults` (`IOptions`-configurable,
default 3 — matching every other comparable cap in this codebase, e.g.
`AnthropicSettings.MaxEventsForAnalysis`). The interface itself is
documented as never-throws: this implementation has no I/O so it can't
throw today, but the contract is locked in now so the Scaling Phase 1
`VectorIncidentContextRetriever` (a real network call) degrades to an
empty result on failure instead of turning a nice-to-have enrichment into
a failed reconstruct call.

---

## 5. Event schema

| Field | Type | Required | Notes |
|-------|------|----------|-------|
| `timestamp` | string (ISO 8601) | ✅ | Any timezone — normalized to UTC by pipeline |
| `source` | enum | ✅ | `logs`, `deployment` at POC. `queue` deferred post-MVP. Validated in code only — not a MongoDB schema enum. |
| `service` | string | ✅ | e.g. `payment-api`, `order-processor` |
| `type` | string | ✅ | `info`, `warn`, `error` for logs; `deploy_start`, `deploy_complete` for deployment |
| `message` | string | ✅ | Human-readable event summary. See warning below. |
| `anomaly` | bool | ❌ | **Seed/test use only.** Never required at ingestion. System-assigned at Scaling Phase 1. |

**`anomaly` contract rule:** no production caller knows which events are
anomalous at ingestion time — that is what the system surfaces. The ingestion
DTO must treat `anomaly` as optional and ignore it if absent. System-assigned
anomaly flagging belongs on the normalized event record written by the
pipeline, not on the ingestion DTO.

**`queue` source semantics (deferred, post-MVP):** originally planned as an
MVP feature, deferred because no real queue-data producer exists at MVP
either way — both candidate connectors (RabbitMQ Management API, NServiceBus
ServiceControl) are themselves deferred (see `dev_notes.md` Parked Item 6),
so adding the enum value now would have nothing real feeding it. The
flagship demo scenario doesn't need it: the seed dataset's queue-depth-spike
event already tells the deploy → spike → cascade → recovery story tagged as
`source: "logs"`. When a real queue connector lands, `queue` events should
represent discrete error/poison-message occurrences (e.g. dead-letter queue
entries) — not a numeric depth metric — fitting the existing schema as-is
(`type: "error"`, `message`: human-readable summary), with no numeric
`value` field needed. Since events are not schema-enforced by MongoDB,
adding one later costs nothing and isn't worth doing speculatively now.

**`message` field rule:** `message` must be a human-readable summary only —
not a raw stack trace or extended error dump. The `message` field is part of
the deduplication index (unique compound index on `{ timestamp, source,
service, message }`). MongoDB 7.0 (pinned in `docker-compose.yml`) removed
the historical ~1024-byte hard index-key-length limit in 4.4+, so an
oversized `message` doesn't hit a DB-level failure on the version this
project runs — but oversized index keys still bloat the index and hurt
comparison performance, and nothing in the ingestion code enforces a length
cap either way (see `dev_notes.md` item **W**). If extended detail (stack
traces, raw payloads) is needed, store it in a separate optional `detail`
field — not in `message`.

**`incidentId` — does not exist on event documents:** events are never tagged
with an incident. The relationship between an event and an incident is
established at query time by the reconstruction window. Events are immutable
once ingested.

---

## 6. Storage collections

### events
- Immutable once written — raw ingested events preserved as evidence
- Never modified by reconstruction — no `incidentId` field, no back-writes
- Indexes:
  - `{ timestamp: 1, service: 1 }` — reconstruction window queries
  - `{ timestamp: 1, source: 1, service: 1, message: 1 }` unique — deduplication at ingestion
- Events within 500ms of each other flagged as potentially concurrent (NTP
  clock skew across distributed services)

### incidents
- Keyed on `incidentId` — stable primary key fully decoupled from the window
- The window is a mutable field — engineers refine windows during investigation
- **Does NOT store a timeline array.** The timeline is assembled at query time
  by re-querying the events collection using the incident's stored window and
  services filter.
- Stores: `incidentId`, `window`, `services`, `eventCount`, `anomalyCount`,
  `discoveredBy`, `severity`, `notes`, `createdAt`, `updatedAt`, `ai` (null at POC)
- `eventCount` and `anomalyCount` are computed at reconstruction time and
  cached on the incident document — no re-count needed on every read
- `createdAt` + `updatedAt` track reconstruction history

**Key design decision — incident identity:** the time window is not a stable
identity for an incident. An engineer will widen or shift the window as they
investigate — that is the same incident, not a new one. Providing an existing
`incidentId` on a reconstruct call updates the record rather than creating a
new one. **Known gap:** reconstruction and persistence are not atomic. A
reconstruct call reads the incident, then runs the event re-query, sanitization
and, if the dual-mode gate passes, the Anthropic call (up to
`Anthropic:TimeoutSeconds`, 30s by default). Only then does it write the full
document with `ReplaceOneAsync(IsUpsert = true)`, with no
version/optimistic-concurrency check. Any concurrent writer of the same
`incidentId`, whether a `PATCH /incidents/{id}` or another reconstruct, is
last-write-wins, and whichever write lands second silently overwrites the
first. A `DELETE /incidents/{id}` that lands during the AI call is undone,
because the upsert re-creates the record. Documented, not fixed. See
`dev_notes.md` item **AE** and `api-spec.md`'s implementation notes.

**Key design decision — event-to-incident relationship:** `GET /incidents/{id}/events`
works by loading the incident document, reading its current `window` and
`services`, and querying the events collection with those parameters. It does
not use a stored timeline. It always reflects the current window, even after
a window update.

**Deletion:** `DELETE /incidents/{id}` hard-deletes the entire incident
document — no soft-delete/tombstone field. This only removes the
`incidents`-collection record; the `events` collection is never touched,
since events are immutable and never tagged with `incidentId` in the first
place. The underlying events remain queryable — they're just no longer
grouped under that incident record until a fresh `POST /incidents/reconstruct`
re-groups them (under a new `incidentId` — the old one is unrecoverable).

---

## 7. Deduplication

Deduplication is owned entirely by ingestion. Normalization owns no dedup logic.

**Ingestion dedup — exact match at write time:**
Before persisting an event, ingestion checks for an identical existing event.
The dedup key is `timestamp + source + service + message`, enforced via a
MongoDB unique compound index. Duplicate events are dropped and counted in
the `duplicatesDropped` field of the ingest response.

**Why this is sufficient:** the dedup key covers the realistic duplicate
scenarios — log shipper retries on network failure, CI pipeline re-triggers,
multiple shippers tailing the same file, manual re-ingestion of the seed
dataset. Near-duplicates that differ in content are valid distinct events and
are kept.

**What normalization does not do:** normalization does not deduplicate. It
normalizes — UTC conversion, source/type tagging, validation. If two events
pass the ingestion dedup check, both are valid records.

---

## 8. API contract

### Base URL

Production (behind Caddy — see §2 and `docs/mvp-3rdparty-readiness-design.md` §2):
```
https://<domain>/api
```

Local default (`docker-compose up` with no `SITE_DOMAIN`, served by Caddy with its local
self-signed cert; pass `-k` to curl):
```
https://localhost/api
```

Local dev without Caddy (`docker-compose.override.yml` in place, or running outside
Docker):
```
http://localhost:5000
```

### Endpoints summary

| Method | Path | Purpose | Stage |
|--------|------|---------|-------|
| `POST` | `/events/ingest` | Push batch of events | POC |
| `POST` | `/incidents/reconstruct` | Reconstruct from pushed events | POC |
| `GET` | `/incidents` | List all incidents (lean summary) | MVP |
| `GET` | `/incidents/{id}` | Retrieve stored incident | POC |
| `PATCH` | `/incidents/{id}` | Update severity/notes/discoveredBy | MVP |
| `DELETE` | `/incidents/{id}` | Hard-delete an incident | MVP |
| `GET` | `/incidents/{id}/events` | Full event detail with filters | POC |
| `POST` | `/incidents/reconstruct/pull` | Reconstruct via pull connector | MVP+ |

---

### POST /events/ingest

```json
// Request
{
  "events": [
    {
      "timestamp": "2024-03-15T14:03:00Z",
      "source": "deployment",
      "service": "payment-api",
      "type": "deploy_start",
      "message": "Deployment started: payment-api v2.4.1.",
      "anomaly": false          // optional, seed/test only
    }
  ]
}

// Response 200
{
  "ingested": 1,
  "duplicatesDropped": 0
}
```

---

### POST /incidents/reconstruct

```json
// Request
{
  "incidentId": "inc-001",          // optional — omit to create new
  "window": {
    "start": "2024-03-15T14:00:00Z",
    "end":   "2024-03-15T14:25:00Z"
  },
  "services": ["payment-api"],      // optional — all services if omitted
  "discoveredBy": "dan@company.com",
  "severity": "high",
  "notes": "Free text."
}

// Response 200
{
  "incidentId": "inc-001",
  "window": { "start": "...", "end": "..." },
  "services": ["payment-api"],
  "eventCount": 18,
  "anomalyCount": 9,
  "discoveredBy": "dan@company.com",
  "severity": "high",
  "notes": "Free text.",
  "createdAt": "2024-03-15T14:32:00Z",
  "updatedAt": "2024-03-15T14:32:00Z",
  "timeline": [
    {
      "timestamp": "2024-03-15T14:03:00Z",
      "source": "deployment",
      "service": "payment-api",
      "type": "deploy_start",
      "message": "Deployment started: payment-api v2.4.1.",
      "anomaly": false
    }
  ],
  "ai": null                        // always null at POC
}
```

**Reconstruct behaviour:**
- No `incidentId` → creates new record, returns generated ID
- `incidentId` provided → updates existing record, returns same ID
- Reconstruction and persistence are **not** atomic: the read, the AI call and
  the upsert run in sequence with no concurrency check, so concurrent writers
  are last-write-wins and a concurrent `DELETE` can be undone (known gap,
  `dev_notes.md` item **AE**)
- The `timeline` array in the response is assembled at request time from the
  events collection — it is never stored on the incident document

---

### GET /incidents

Returns a lean summary of every stored incident — not the full
`ReconstructResponse`/timeline shape. No per-incident events re-query: uses
the incident document's own cached `eventCount`/`anomalyCount`. Sorted by
`updatedAt` descending. No pagination at MVP — always returns the full list
(`[]` when there are no incidents, never a 404).

```json
// Response 200
[
  {
    "incidentId": "inc-001",
    "window": { "start": "...", "end": "..." },
    "services": ["payment-api"],
    "eventCount": 18,
    "anomalyCount": 9,
    "severity": "high",
    "discoveredBy": "dan@company.com",
    "createdAt": "...",
    "updatedAt": "...",
    "aiMode": "confident"
  }
]
```

`notes` is deliberately omitted from this shape (it can be long free text —
fetch the full value via `GET /incidents/{id}`). `aiMode` is just the mode
string, not the full `ai` object — `null` when the AI layer was never
invoked, same null-means-never-invoked contract as `ai` elsewhere.

---

### GET /incidents/{incidentId}

Returns the full stored incident record with timeline assembled at query time.
Same response shape as `POST /incidents/reconstruct`. No re-reconstruction —
returns stored metadata with timeline assembled fresh from the events collection.

---

### PATCH /incidents/{incidentId}

Metadata-only update — only `severity`, `notes`, and `discoveredBy` are
patchable. `window`/`services` remain reconstruct-only. A `null`/absent field
in the request body means "leave unchanged," not "clear the field" — there is
currently no way to explicitly clear one of these fields back to `null` via
either this endpoint or `POST /incidents/reconstruct`; send `""` as a
workaround (see `dev_notes.md` item **P** for why this wasn't solved
properly at MVP). Response shape is identical to `GET /incidents/{incidentId}`
— the timeline is re-assembled from the current (unchanged) window, and the
AI service is never re-invoked.

```json
// Request
{
  "severity": "high",
  "notes": "Escalated to on-call.",
  "discoveredBy": "dan@company.com"
}
```

Error responses: `404` if `incidentId` is not found.

---

### DELETE /incidents/{incidentId}

Hard-deletes the incident document. `204 No Content` on success, `404` if
`incidentId` is not found. Only the `incidents`-collection record is
removed — the `events` collection is never touched, since events are
immutable and never tagged with `incidentId`. The underlying events remain
queryable; they're just no longer grouped under that incident record. No
soft-delete — this is irreversible, and any `severity`/`notes`/`discoveredBy`
metadata is lost along with the record.

---

### GET /incidents/{incidentId}/events

Returns full event objects. Loads the incident document, reads its current
`window` and `services`, queries the events collection with those parameters
plus any additional query filters. Always reflects the current window.

Supports query parameter filters:

| Parameter | Type | Example |
|-----------|------|---------|
| `type` | string | `?type=error` |
| `anomaly` | bool | `?anomaly=true` |
| Combined | — | `?type=error&anomaly=true` |

```json
// Response 200
{
  "incidentId": "inc-001",
  "filters": { "type": "error", "anomaly": true },
  "eventCount": 9,
  "events": [
    {
      "id": "evt-001",
      "timestamp": "2024-03-15T14:03:22Z",
      "source": "logs",
      "service": "payment-api",
      "type": "error",
      "message": "QueueDepth exceeded threshold: 847.",
      "anomaly": true,
      "ingestedAt": "2024-03-15T14:30:00Z",
      "normalizedAt": "2024-03-15T14:30:01Z"
    }
  ]
}
```

---

### POST /incidents/reconstruct/pull (MVP+)

```json
// Request
{
  "incidentId": "inc-001",          // optional
  "window": {
    "start": "2024-03-15T14:00:00Z",
    "end":   "2024-03-15T14:25:00Z"
  },
  "connector": {
    "type": "mongodb",              // "mongodb" | "seq"
    "collection": "app-logs"        // optional, defaults to configured default
  },
  "services": ["payment-api"],
  "discoveredBy": "dan@company.com",
  "severity": "high"
}
```

Response shape is identical to `POST /incidents/reconstruct`. The caller
cannot distinguish push from pull in the response — the timeline is the same
structure regardless of ingestion mode.

Error responses include `502` (connector unreachable) and `504` (connector
pull timed out), plus `400` (missing/invalid window, unknown connector type,
or a pulled event with an unparseable/missing timestamp), `404` (`incidentId`
provided but not found), `422` (a pulled event has an unrecognized
`source` value), and `413` (pulled batch exceeds the configured `maxItems`
cap — see `dev_notes.md` item **T** for a known pagination-related caveat on
busy pull windows).

**Persistence:** events fetched by a connector are written through the normal
ingestion pipeline (dedup index included) into the `events` collection
*before* reconstruction runs — identical treatment to pushed events. This
preserves the re-query-by-window invariant identically for both ingestion
paths: a window update on a pull-sourced incident re-fetches from the local
`events` collection exactly like a push-sourced one. `ingested`/
`duplicatesDropped` counts are not part of the reconstruct response (that's
`/events/ingest`-only) — the write-through happens silently; only
`eventCount`/`anomalyCount` surface here.

**Connector implementations:**
- **MongoDB** (MVP) — reads from a second Mongo collection. Proves the pull
  abstraction is generic; not itself a production data source (the app
  doesn't otherwise keep an external Mongo collection of its own events).
- **Seq** (3rd-Party Readiness stage) — reads from a Seq instance's Events
  API over HTTP/JSON, independent of `IConnectorEventMapper`'s BSON-coupled
  mapping (Seq owns its own mapping logic — see
  `docs/mvp-3rdparty-readiness-design.md` §1). Built ahead of the
  File/directory connector below, per explicit direction — see
  `dev_notes.md` Parked Item 6 for the Tier-ranking this deviates from.

**Deferred, not yet built:**
- **File/directory** — reads JSON-lines (or similar) files from a configured
  path, parsed via a mapping-profile layer into the event schema. No live
  infrastructure or credentials required from a design partner — they can
  hand over static exports instead of granting API/DB access. Also doubles as
  the test-fixture mechanism (the seed dataset is already a file). Reading
  raw files with no query engine (full-scan + filter rather than a native
  time-range query) is architecturally distinct enough from MongoDB's
  query-based pull to meaningfully stress-test the shared connector machinery
  — mapping profiles, the `ConnectorException` hierarchy, and the
  window-filter contract — that later connectors (Elasticsearch, SQL Server,
  etc.) will reuse cheaply. See `dev_notes.md` Parked Item 6 for the full
  deferred connector landscape and why Elasticsearch/SQL Server were moved
  out of MVP.

Windows Event Log support, if added later, should be a **File-connector
format** (parsing exported `.evtx` files) rather than a live connector — a
live `EventLogReader` connector requires a Windows host, which conflicts with
the Linux Docker deployment model.

---

### AI response fields (MVP+)

`ai.mode` is a three-state enum: `confident` | `humble` | `unavailable`.
`ai: null` means the AI layer was never invoked for this incident.
`ai: { "mode": "unavailable", ... }` means it was invoked but failed
(API error, timeout, rate limit) — these two are deliberately distinct so a
caller can tell "not analyzed yet" from "analysis attempted and failed."

```json
// Confident mode
"ai": {
  "mode": "confident",
  "summary": "A deployment of payment-api at 14:03 triggered a queue depth spike...",
  "rootCauseHypotheses": [
    {
      "rank": 1,
      "confidence": "high",
      "description": "Deployment v2.4.1 introduced a connection pool misconfiguration.",
      "triggerEvent": {
        "eventId": "evt-001",
        "timestamp": "2024-03-15T14:03:00Z",
        "service": "payment-api",
        "type": "deploy_start"
      }
    }
  ],
  "truncatedEventCount": null
}
```

```json
// Humble mode — signal too thin for a confident hypothesis
"ai": {
  "mode": "humble",
  "reason": "Signal quality below the confident-mode threshold: no deployment events (minimum 1), 8 events (minimum 15), only 1 source(s) (minimum 2).",
  "missingSignal": "No deployment event in window; fewer than the required 15 events; fewer than the required 2 sources.",
  "mostAnomalousEvent": {
    "eventId": "evt-004",
    "timestamp": "2024-03-15T14:03:22Z",
    "service": "payment-api",
    "type": "error"
  }
}
```

`reason` and `missingSignal` both enumerate **every** confident-mode condition that
failed — not just one — so the example above lists all three conditions that actually
fail for its numbers (0 deployment events, 8 total events, 1 source), rather than a
partial subset.

```json
// Unavailable mode — invoked but failed
"ai": {
  "mode": "unavailable",
  "reason": "Request to the AI provider timed out."
}
```

`reason` is always a short, curated message — never the raw SDK exception text or response
body. See `api-spec.md`'s "AI fields" section for the full set of curated messages.

`eventId` on `triggerEvent` lets a caller deep-link straight to the specific
event via `GET /incidents/{id}/events` instead of re-matching by
timestamp+service+type.

`truncatedEventCount` (confident mode only) is set when the timeline exceeded
`maxEventsForAnalysis` and was capped before being sent to the model (see §9)
— `null`/omitted when no truncation occurred. `humble` mode has no
`summary`/`rootCauseHypotheses`; it instead carries `missingSignal` (what
condition of the confident-mode gate failed) and `mostAnomalousEvent` (a
`TriggerEvent`-shaped pointer to the single most anomalous event in the
window, so the caller has somewhere to start even without a hypothesis).

---

## 9. AI layer design (MVP+)

The LLM receives a clean, sanitized, chronologically ordered timeline — not
raw logs. Sanitization is performed by `ISanitizationService` (a domain
service, not HTTP middleware) immediately before the LLM call. It is
responsible for: event summarization, root cause hypothesis generation
(ranked, framed as suggestions not conclusions), signal clustering, and
anomaly flagging.

**Model:** Claude Sonnet 5 via the Anthropic SDK, behind `IIncidentAIService`.
Root cause hypothesis generation here is a bounded, single-shot structured
generation task over a small, already-ordered timeline — not open-ended
multi-step reasoning — so Sonnet 5 reaches near-Opus quality at a fraction of
the cost. Swappable to Opus with a one-class change if quality doesn't hold up
against real incidents. Use `output_config.format` (structured outputs) to
enforce the `ai` response schema directly rather than parsing free text.

**Reference context:** `IIncidentContextRetriever` supplies similar-incident
context to inject into the prompt alongside the timeline (see §4). At MVP
this is a small static/curated corpus, not the model's own knowledge — it
does not replace the dual-mode gate below, which remains the authoritative
signal-quality check regardless of what reference context is found.

**Why RAG isn't a prerequisite for safe output at MVP:** the risk of an LLM
producing confident-sounding output from insufficient data is addressed by
two things that already exist independent of retrieval — the dual-mode gate
below (which prevents confident-mode analysis from running at all when
in-incident signal is thin) and the deterministic reconstruction pipeline
(which hands the LLM an already-ordered, sanitized narrative rather than raw
scattered logs). Retrieval augmentation improves hypothesis quality via
precedent later; it is not what prevents garbage output now.

**Context window strategy (large timelines):** no chunking or map-reduce
summarization at MVP — real incident volumes are expected to stay well within
Sonnet 5's context window. Instead, a simple config-driven cap
(`maxEventsForAnalysis`, e.g. 500) truncates oversized windows, prioritizing
anomalous events and reporting a truncation count (e.g.
`truncatedEventCount`) so the model doesn't silently reason over an
incomplete picture without flagging it. Chunked/hierarchical summarization is
deferred to Scaling Phase 1, where it pairs naturally with the RAG work
already planned there.

### Dual-mode runtime behaviour

**Implemented — Feature 11.** `ReconstructionService.EvaluateConfidentModeGate`
evaluates all four conditions below against the sanitized timeline immediately
after sanitization, before `AttemptConfidentAnalysisAsync` (context retrieval +
the LLM call) is ever reached. Thresholds are `IOptions<ConfidentModeGateSettings>`-configurable
(config section `ConfidentModeGate`).

| Mode | Trigger (all conditions required) | Behaviour |
|------|----------------------------------|-----------|
| **Confident** | 1+ deployment event; 15+ events; 2+ sources; within 30-min correlation window | Root cause hypothesis with explicit reasoning |
| **Humble** | Any condition fails | States what is missing; surfaces most anomalous event; never guesses |

All thresholds are configurable via environment/config, and are evaluated in
.NET *before* the LLM call — the gate itself never involves the model.
Humble mode is as important as confident mode — a system that always
produces an answer regardless of signal quality creates false confidence at
exactly the wrong moment.

**Threshold definitions:**
- **Correlation window** is the full event span of the timeline being
  reconstructed — `latest event timestamp − earliest event timestamp` across
  *all* events, not a rolling or pairwise window and not a filter on which
  events count toward the other three thresholds. A span greater than the
  configured `CorrelationWindowMinutes` fails this condition.
- **Most anomalous event** (surfaced in humble mode via `mostAnomalousEvent`)
  is the earliest event with `anomaly == true`; if none are anomaly-flagged,
  the earliest event with `type == "error"`; if neither exists, the field is
  omitted. `anomaly` is only reliably populated in seed/test data at MVP (see
  CLAUDE.md), so the `error`-type fallback gives humble mode something to
  point to for real, non-seed data too. Same-timestamp ties are broken by the
  timeline's original event order (stable sort) — not otherwise specified.
- When more than one condition fails, `reason` and `missingSignal` both
  enumerate **every** failed condition, not just one — see the humble-mode
  example above.

---

## 10. Testing rules

Every component gets a parallel unit test project. No exceptions — this
applies to POC, MVP, Scaling, and all future components.

**Frontend carve-out (`client/`, added 2026-08-25):** the React SPA follows
this section's "written alongside the feature, never after" discipline, but
via Vitest + React Testing Library with colocated `*.test.tsx` files, not a
separate `.Tests` project or xUnit — neither applies to TypeScript. See §3
of this document's Locked Decisions and `mvp-3rdparty-readiness-design.md`
§3's own Testing section for the concrete test list.

**Naming:** `IncidentTimeline.Ingestion` → `IncidentTimeline.Ingestion.Tests`

**Rules:**
- Unit tests: no database dependency — mock via interfaces
- Integration tests: real MongoDB instance via docker-compose
- Tests are written alongside the feature, never after
- No component implementation is generated without its test project
- Integration test *cases* are threaded into whichever feature they verify
  (e.g. dedup and connector-persistence cases land with the connector work,
  the window-update invariant lands with the incident-record work) — the
  `IncidentTimeline.IntegrationTests` project provides the shared harness
  (docker-compose Mongo, base fixtures), it is not itself where test-writing
  effort is scoped. A feature's day estimate includes writing its own
  integration test cases, not just its unit tests.

**Framework:** xUnit

**Key test cases per component:**
- Ingestion: valid event accepted; required fields enforced; `anomaly` optional
  and ignored if absent; duplicate event dropped and counted in `duplicatesDropped`;
  second ingest of seed dataset returns `duplicatesDropped: 32, ingested: 0`
- Normalization: UTC conversion correct; tagging applied; no dedup logic present
- Reconstruction: chronological order correct; window filter correct;
  multi-service results correctly interleaved
- Incident record: new record on no `incidentId`; existing record updated when
  `incidentId` provided; window is mutable on update
- Incident record (window update): after a window update, `GET /incidents/{id}/events`
  returns events matching the NEW window, not the original window — key
  correctness invariant for the re-query-by-window model
- Sanitization: each of the 4 PII categories (email, phone, IP, secrets/tokens) redacted
  in `message` and in `detail`; non-PII fields preserved on a redacted event; clean events
  pass through unchanged with no log emitted; known limitation covered explicitly — a bare,
  context-free `token=`/`secret=`-style value is redacted even when not a credential (see
  `dev_notes.md` Parked Item 10), while compound identifiers like `cache_key=` are not

---

## 11. Build stages

### POC — 2 weeks
Goal: prove the ingestion → normalization → reconstruction → REST API pipeline end-to-end.

| # | Feature | Days |
|---|---------|------|
| 1 | Project scaffold — ASP.NET Core, MongoDB driver, docker-compose | 0.5 |
| 2 | Ingestion endpoint — batch POST, push only, seed dataset | 1 |
| 3 | Normalization pipeline — UTC, tagging | 1.5 |
| 4 | Reconstruction — query by window, sort, assemble timeline at query time | 1.5 |
| 5 | Incident story endpoint — GET structured timeline JSON | 1 |
| 6 | ISanitizationService stub — passive, logs what it would strip | 0.5 |
| — | Buffer | 2 |
| — | **Total** | **8 + 2 = 10 days** |

Success criterion: POST a batch of mixed events, GET back a clean ordered
timeline JSON. No AI, no frontend, no auth.

### MVP — 2 weeks
Goal: production-ready and genuinely useful.

| # | Feature | Days |
|---|---------|------|
| 8 | `IEventSourceConnector` interface + MongoDB pull connector (architecture proof); includes dedup/persistence integration test cases | 2 |
| 8b | `IEventSourceConnector` — File/directory connector + mapping-profile layer (no live infra needed; doubles as test-fixture mechanism) | 1.5 |
| 9 | `ISanitizationService` — full PII scrubbing | 1.5 |
| 10 | LLM integration — Anthropic SDK (Claude Sonnet 5), `IIncidentAIService` | 2 |
| 10b | `IIncidentContextRetriever` — static curated context corpus | 0.5 |
| 11 | Dual-mode AI behaviour — configurable signal quality evaluation (implemented) | 1.5 |
| 12 | API response schema — deterministic/AI field separation, `mode` field (3-state incl. `unavailable`); includes window-update invariant test for pull-sourced incidents | 1 |
| 13 | API key authentication — `X-Api-Key` header (implemented) | 0.5 |
| — | Integration test harness scaffold (`IncidentTimeline.IntegrationTests` — docker-compose Mongo, base fixtures only; feature-level test cases are counted within each feature above, not here) | 0.5 |
| — | Buffer | 2 |
| — | **Total** | **11 + 2 = 13 days** |

Feature 7 (queue as third source) is deferred post-MVP — no real queue-data
producer exists at MVP either way (both candidate connectors are themselves
deferred; see `dev_notes.md` Parked Item 6), and the flagship demo scenario
already works with the queue-depth-spike event tagged as `source: "logs"`.
It should land alongside whichever real queue connector eventually ships,
not ahead of one with nothing to feed it.

Features 8b and 10b are new additions beyond the original MVP scope (see
`dev_notes.md` for the reasoning behind each). Elasticsearch and SQL Server
were both considered as the MVP's second/third connector and explicitly
deferred — see `dev_notes.md`'s connector landscape entry for the full
reasoning and candidate list. Which connector comes after File is
deliberately left undecided, to be chosen post-MVP once real usage data
exists rather than from ICP analysis alone.

### Scaling Phase 1 — 2 weeks

| # | Feature | Days |
|---|---------|------|
| 14 | Qdrant container — docker-compose, embedding schema, .NET client | 1 |
| 15 | Embedding pipeline — generate + store vector embeddings | 2 |
| 16 | RAG integration — swap `IIncidentContextRetriever`'s implementation to Qdrant-backed vector search (DI registration change only; no call-site changes) | 2 |
| 17 | Rule-based anomaly detection — statistical flagging, configurable thresholds | 1.5 |
| 18 | React dashboard — incident viewer, deterministic/AI separation. **Delivered early, 2026-08-25**, via the 3rd-Party Readiness stage's React SPA (`client/`) — see `docs/mvp-3rdparty-readiness-design.md` §3. Shipped read-only; a pull-reconstruct screen (`POST /incidents/reconstruct/pull`) added 2026-08-26 makes it no longer strictly read-only — severity/notes editing and the push-reconstruct form remain deferred. | 1.5 |
| — | Buffer | 2 |
| — | **Total** | **8 + 2 = 10 days** |

### Scaling Phase 2+
- Python microservice extraction (RAG + embedding logic)
- Fine-tuned model option
- Azure deployment (Container Apps or AKS)
- JWT authentication when multi-user access required

---

## 12. Seed dataset

File: `seed/seed_events.json`
32 events · 2 services · 2 sources · 13 anomalies

Scenario narrative:
- `14:00–14:02` — baseline noise, both services healthy
- `14:03:00` — `deploy_start` payment-api v2.4.1 ← root cause
- `14:03:22` — queue depth spike (847, expected <50) ← first anomaly, 22s after deploy
- `14:03:45` — `deploy_complete` (45s duration)
- `14:03:51–14:06` — cascading failure: pool exhaustion → timeouts → circuit breaker open
- `14:07–14:09` — downstream: order-processor SLA breaches
- `14:10–14:15` — circuit breaker probes, eventual recovery
- `14:15–14:20` — backlog draining, normal operation resumed

The `anomaly` field in the seed is pre-marked for test assertions only.
In production ingestion it is optional and ignored if absent.

---

## 13. Project structure

```
/
├── src/
│   ├── IncidentTimeline.Api/
│   ├── IncidentTimeline.Core/            (AIResult, IncidentEvent, Incident — dependency-free)
│   ├── IncidentTimeline.Connectors/      (IEventSourceConnector — MongoDB, Seq)
│   ├── IncidentTimeline.Ingestion/
│   ├── IncidentTimeline.Normalization/
│   ├── IncidentTimeline.Reconstruction/
│   └── IncidentTimeline.Sanitization/
├── tests/
│   ├── IncidentTimeline.Api.Tests/
│   ├── IncidentTimeline.Connectors.Tests/
│   ├── IncidentTimeline.Ingestion.Tests/
│   ├── IncidentTimeline.Normalization.Tests/
│   ├── IncidentTimeline.Reconstruction.Tests/
│   └── IncidentTimeline.Sanitization.Tests/
│   (IncidentTimeline.IntegrationTests — planned, not yet built; see dev_notes.md Parked Item 9)
├── client/                               (React SPA — Vite/TS, colocated Vitest tests, see §3/§10)
├── seed/
│   └── seed_events.json
├── docs/
│   ├── architecture.html
│   ├── architecture.md
│   ├── design_document.md
│   ├── dev_notes.md
│   ├── product_brief.md
│   ├── mvp-3rdparty-readiness-design.md
│   ├── mvp-3rdparty-readiness-sequencing.md
│   └── api-spec.md
├── CLAUDE.md
├── docker-compose.yml
└── README.md
```
