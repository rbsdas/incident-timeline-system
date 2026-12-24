# Incident Timeline System — API Specification

> POC scope. MVP+ additions are noted inline but not implemented at POC stage.

---

## Base URL

Production (behind Caddy — see `docs/mvp-3rdparty-readiness-design.md` §2):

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

**Consumers:** a React SPA (`client/`) is a first-party consumer of this API, added ahead
of its originally-planned Scaling Phase 1 slot — see `docs/mvp-3rdparty-readiness-design.md`
§3. Read-only as of 2026-08-25; as of 2026-08-26 it also drives
`POST /incidents/reconstruct/pull` via its New Reconstruction screen, so it is no longer
strictly read-only. It calls only the endpoints documented below (no new endpoints,
fields, or error codes were added for it) via a same-origin `/api` relative path, proxied
to this base URL in dev and by Caddy in production.

---

## Authentication

Every endpoint below requires an `X-Api-Key` header set to the configured shared API key. A request missing the header, or presenting an incorrect value, receives `401 Unauthorized` before any endpoint-specific validation runs:

```json
{ "error": "Missing or invalid API key." }
```

MVP scope is a single shared key, configured via `dotnet user-secrets` (Development) or the `ApiKey__Key` environment variable (other environments) — never in `appsettings.json`, same convention as `Anthropic:ApiKey`. As of the Caddy/TLS reverse proxy (`docs/mvp-3rdparty-readiness-design.md` §2), the API is reachable over `https://<domain>/api` in production — Caddy terminates TLS and `api`/`mongodb` no longer publish ports directly, so this key is no longer transmitted over plaintext HTTP when the API is reached cross-machine. See `dev_notes.md` Parked Item 4 for the reasoning trail and the JWT upgrade path for when multi-user access becomes a real requirement.

---

## Endpoints

### 1. Ingest events

```
POST /events/ingest
```

Accepts a batch of mixed events from any combination of sources. Events are persisted immediately to the `events` collection before normalization. The raw ingested record is preserved as evidence regardless of downstream pipeline operations.

Deduplication happens at ingestion time. Before persisting each event, ingestion checks for an exact match on `timestamp + source + service + message` via a unique compound index. Duplicate events are dropped and counted in `duplicatesDropped`. Normalization owns no deduplication logic.

#### Request body

```json
{
  "events": [
    {
      "timestamp": "2024-03-15T14:03:00Z",
      "source": "deployment",
      "service": "payment-api",
      "type": "deploy_start",
      "message": "Deployment started: payment-api v2.4.1. Triggered by: ci-pipeline.",
      "anomaly": false
    },
    {
      "timestamp": "2024-03-15T14:03:22Z",
      "source": "logs",
      "service": "payment-api",
      "type": "error",
      "message": "QueueDepth exceeded threshold: 847. Expected: <50.",
      "anomaly": true
    }
  ]
}
```

#### Request fields

| Field | Type | Required | Notes |
|-------|------|----------|-------|
| `events` | array | ✅ | Minimum 1 event |
| `events[].timestamp` | string (ISO 8601) | ✅ | Any timezone — normalized to UTC by pipeline |
| `events[].source` | enum | ✅ | `logs`, `deployment`. `queue` added at MVP |
| `events[].service` | string | ✅ | e.g. `payment-api`, `order-processor` |
| `events[].type` | string | ✅ | `info`, `warn`, `error` for logs; `deploy_start`, `deploy_complete` for deployment |
| `events[].message` | string | ✅ | Human-readable summary only — not raw stack traces. Part of the dedup index; keep it short. No length cap is currently enforced by the API (see `dev_notes.md` item W). |
| `events[].anomaly` | bool | ❌ | Seed/test use only. Ignored if absent. Never a required field. |

#### Response `200 OK`

```json
{
  "ingested": 2,
  "duplicatesDropped": 0
}
```

#### Response fields

| Field | Type | Notes |
|-------|------|-------|
| `ingested` | int | Count of events successfully persisted |
| `duplicatesDropped` | int | Count of events dropped by deduplication (identical `timestamp + source + service + message`) |

#### Error responses

| Status | Condition |
|--------|-----------|
| `401` | Missing or invalid `X-Api-Key` header |
| `400` | Missing required fields, unparseable timestamp, empty events array |
| `422` | Unknown `source` value |
| `413` | Batch exceeds the configured `maxItems` cap (default 1000, configurable) |

---

### 2. Reconstruct incident timeline

```
POST /incidents/reconstruct
```

Queries events by window, normalizes, sorts chronologically, and assembles the timeline. Persists the incident record (metadata and counts only — the timeline array is never stored). Returns the assembled timeline in the response.

If `incidentId` is provided, the existing incident record is updated with the new window. If omitted, a new incident record is created and a generated `incidentId` is returned.

Reconstruction and persistence are **not** atomic (known gap). The incident is read first, then the timeline is rebuilt and analyzed, which can include an Anthropic call of up to 30s. Finally the full document is written as an upsert with no concurrency check. Concurrent writes to the same `incidentId` are last-write-wins, and a `DELETE` that lands during the call is undone (the record is re-created). See [Notes for implementation](#notes-for-implementation) and `dev_notes.md` item **AE**.

#### Request body

```json
{
  "incidentId": "inc-2024-03-15-001",
  "window": {
    "start": "2024-03-15T14:00:00Z",
    "end":   "2024-03-15T14:25:00Z"
  },
  "services": ["payment-api", "order-processor"],
  "discoveredBy": "dan@company.com",
  "severity": "high",
  "notes": "Triggered after deploy alert from CI pipeline."
}
```

#### Request fields

| Field | Type | Required | Notes |
|-------|------|----------|-------|
| `incidentId` | string | ❌ | If provided, updates existing record. If omitted, creates new. |
| `window.start` | string (ISO 8601 UTC) | ✅ | Inclusive |
| `window.end` | string (ISO 8601 UTC) | ✅ | Inclusive |
| `services` | string[] | ❌ | Filter events to these services only. If omitted, all services in window are included. |
| `discoveredBy` | string | ❌ | Metadata — who initiated the reconstruction |
| `severity` | string | ❌ | Metadata — e.g. `low`, `medium`, `high`, `critical` |
| `notes` | string | ❌ | Metadata — free text |

#### Response `200 OK`

```json
{
  "incidentId": "inc-2024-03-15-001",
  "window": {
    "start": "2024-03-15T14:00:00Z",
    "end":   "2024-03-15T14:25:00Z"
  },
  "services": ["payment-api", "order-processor"],
  "eventCount": 32,
  "anomalyCount": 13,
  "discoveredBy": "dan@company.com",
  "severity": "high",
  "notes": "Triggered after deploy alert from CI pipeline.",
  "createdAt": "2024-03-15T14:32:00Z",
  "updatedAt": "2024-03-15T14:32:00Z",
  "timeline": [
    {
      "timestamp": "2024-03-15T14:00:05Z",
      "source": "logs",
      "service": "payment-api",
      "type": "info",
      "message": "Application started. Listening on port 5000.",
      "anomaly": false
    },
    {
      "timestamp": "2024-03-15T14:03:00Z",
      "source": "deployment",
      "service": "payment-api",
      "type": "deploy_start",
      "message": "Deployment started: payment-api v2.4.1.",
      "anomaly": false
    },
    {
      "timestamp": "2024-03-15T14:03:22Z",
      "source": "logs",
      "service": "payment-api",
      "type": "error",
      "message": "QueueDepth exceeded threshold: 847. Expected: <50.",
      "anomaly": true
    }
  ],
  "ai": {
    "mode": "confident",
    "summary": "A deployment of payment-api at 14:03 triggered a queue depth spike, causing processing delays by 14:07.",
    "rootCauseHypotheses": [
      {
        "rank": 1,
        "confidence": "high",
        "description": "Deployment v2.4.1 introduced a connection pool misconfiguration stalling queue consumer threads.",
        "triggerEvent": {
          "eventId": "evt-001",
          "timestamp": "2024-03-15T14:03:00Z",
          "service": "payment-api",
          "type": "deploy_start"
        }
      }
    ],
    "truncatedEventCount": null,
    "referenceIncidents": [
      {
        "incidentId": "INC-1001",
        "summary": "A payment-api deployment introduced a connection pool misconfiguration, causing a queue depth spike and cascading errors in order-processor; recovered within 12 minutes of rollback.",
        "similarity": 0.8
      }
    ]
  }
}
```

#### Response fields

| Field | Type | Notes |
|-------|------|-------|
| `incidentId` | string | Stable identifier. Generated on creation, unchanged on update. |
| `window` | object | The window used for this reconstruction |
| `services` | string[] | Services included. `[]` (empty array, never `null`) when no filter was applied. |
| `eventCount` | int | Total events in timeline. Computed at reconstruction time and cached on the incident record. |
| `anomalyCount` | int | Count of events with `anomaly: true`. Cached alongside `eventCount`. |
| `discoveredBy` | string | From request metadata |
| `severity` | string | From request metadata |
| `notes` | string | From request metadata |
| `createdAt` | string (UTC) | Timestamp of first reconstruction |
| `updatedAt` | string (UTC) | Timestamp of most recent reconstruction |
| `timeline` | array | Chronologically ordered event summaries assembled at request time from the events collection — never stored on the incident document. See timeline entry fields below. |
| `ai` | object\|null | `null` when the AI layer was never invoked for this incident (records predating Feature 10). Otherwise an object with `mode: confident\|humble\|unavailable` — see AI fields below. Every newly-reconstructed incident gets a real (non-null) `ai` value: `confident` on a successful analysis that met the dual-mode gate's signal-quality thresholds, `humble` when the gate's thresholds weren't met (Feature 11 — see `dev_notes.md` item **X**; the LLM is never called in this case), `unavailable` if the AI call itself failed after the gate passed. As of Feature 10b, `confident` and `unavailable` also carry an optional `referenceIncidents` array — see AI fields below. |

#### Timeline entry fields

| Field | Type | Notes |
|-------|------|-------|
| `timestamp` | string (UTC) | Normalized timestamp |
| `source` | string | `logs`, `deployment`, `queue` (MVP+) |
| `service` | string | Service name |
| `type` | string | Normalized event type |
| `message` | string | Event message |
| `anomaly` | bool \| null | System-assigned at Scaling Phase 1. At POC reflects the seed value if present; `null` when the source event was never evaluated (the common case for non-seed data) — never coerced to `false`, since that would assert "confirmed not anomalous" for an event that was simply never checked. |

#### AI fields — MVP+ only

```json
// Confident mode
"ai": {
  "mode": "confident",
  "summary": "A deployment of payment-api at 14:03 triggered a queue depth spike, causing processing delays by 14:07.",
  "rootCauseHypotheses": [
    {
      "rank": 1,
      "confidence": "high",
      "description": "Deployment v2.4.1 introduced a connection pool misconfiguration stalling queue consumer threads.",
      "triggerEvent": {
        "eventId": "evt-001",
        "timestamp": "2024-03-15T14:03:00Z",
        "service": "payment-api",
        "type": "deploy_start"
      }
    }
  ],
  "truncatedEventCount": null,
  "referenceIncidents": [
    {
      "incidentId": "INC-1001",
      "summary": "A payment-api deployment introduced a connection pool misconfiguration, causing a queue depth spike and cascading errors in order-processor; recovered within 12 minutes of rollback.",
      "similarity": 0.8
    }
  ]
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

`reason` and `missingSignal` on a `humble` result both enumerate **every** confident-mode
condition that failed, not just one — the example above lists all three conditions that
actually fail for its numbers (0 deployment events, 8 total events, 1 source). The four
confident-mode conditions (1+ deployment event, 15+ events, 2+ sources, within a 30-minute
correlation window — all `IOptions`-configurable) are evaluated entirely in .NET before any
AI call; `mostAnomalousEvent` is the earliest `anomaly: true` event, or if none are flagged,
the earliest `type: "error"` event, or omitted if neither exists. See `dev_notes.md` item
**X** and `design_document.md` §9 for the full gate definition.

```json
// Unavailable mode — invoked but failed (e.g. AI provider timeout, auth error, rate limit)
"ai": {
  "mode": "unavailable",
  "reason": "AI provider rate limit exceeded.",
  "referenceIncidents": [
    {
      "incidentId": "INC-1001",
      "summary": "A payment-api deployment introduced a connection pool misconfiguration, causing a queue depth spike and cascading errors in order-processor; recovered within 12 minutes of rollback.",
      "similarity": 0.8
    }
  ]
}
```

`reason` is always a short, curated message mapped from the failure category (timeout,
authentication, rate limit, malformed response, etc.) — never the raw SDK exception text,
response body, or request ID. Full exception detail is logged server-side only.

`eventId` on `triggerEvent`/`mostAnomalousEvent` lets a caller deep-link to the specific event via
`GET /incidents/{id}/events` instead of re-matching by timestamp+service+type. `truncatedEventCount`
(confident mode only) is set when the timeline exceeded the configured `maxEventsForAnalysis` cap and
was truncated before being sent to the model — `null`/omitted when no truncation occurred.

`referenceIncidents` (`incidentId`, `summary`, `similarity` — Feature 10b) lists the past incidents
retrieved from `IIncidentContextRetriever` and fed into the LLM prompt alongside the timeline, echoed
back for debugging visibility into what informed (or, in `unavailable` mode, what was fed into a
failed attempt at) a given result. `null`/omitted when no reference incidents matched. Present on
`confident` and `unavailable` only — **never on `humble` mode**, since humble-mode results are
constructed directly without ever calling the AI service or retrieving context in the first place.
At MVP, `incidentId` is a synthetic label from the static curated corpus (e.g. `"INC-1001"`) — **not**
a real, queryable incident: `GET /incidents/INC-1001` returns 404. This becomes a real, deep-linkable
ID at Scaling Phase 1 once past incidents are actually written into Qdrant (Feature 15).

#### Error responses

| Status | Condition |
|--------|-----------|
| `401` | Missing or invalid `X-Api-Key` header |
| `400` | Missing window, unparseable timestamps, end before start |
| `404` | `incidentId` provided but not found |

---

### 3. List incidents

```
GET /incidents
```

Returns a lean summary of every stored incident — not the full response shape `POST /incidents/reconstruct`/`GET /incidents/{incidentId}` return. No per-incident re-query of the events collection: `eventCount`/`anomalyCount` come straight from the incident document's own cached values. No pagination at MVP — the full list is returned every time, sorted by `updatedAt` descending. Returns `200` with an empty array (`[]`) when there are no incidents — never a `404`.

#### Response `200 OK`

```json
[
  {
    "incidentId": "inc-2024-03-15-001",
    "window": {
      "start": "2024-03-15T14:00:00Z",
      "end":   "2024-03-15T14:25:00Z"
    },
    "services": ["payment-api", "order-processor"],
    "eventCount": 32,
    "anomalyCount": 13,
    "severity": "high",
    "discoveredBy": "dan@company.com",
    "createdAt": "2024-03-15T14:32:00Z",
    "updatedAt": "2024-03-15T14:32:00Z",
    "aiMode": "confident"
  }
]
```

#### Response fields

| Field | Type | Notes |
|-------|------|-------|
| `incidentId` | string | Stable identifier |
| `window` | object | The incident's current window |
| `services` | string[] | Services included. `[]` (empty array, never `null`) when no filter was applied. |
| `eventCount` | int | Cached on the incident record — not re-derived from the events collection for this endpoint |
| `anomalyCount` | int | Cached alongside `eventCount` |
| `severity` | string \| null | Metadata |
| `discoveredBy` | string \| null | Metadata |
| `createdAt` | string (UTC) | Timestamp of first reconstruction |
| `updatedAt` | string (UTC) | Timestamp of most recent reconstruction or metadata update |
| `aiMode` | string \| null | Just the `ai.mode` value (`confident`\|`humble`\|`unavailable`) — `null` when the AI layer was never invoked for this incident. Same null-means-never-invoked contract as the full `ai` object elsewhere. |

**Deliberately omitted from this shape:** `notes` (can be long free text — fetch the full value via `GET /incidents/{incidentId}`) and the full `ai` object (`summary`, `rootCauseHypotheses`, `referenceIncidents`, etc. — fetch via `GET /incidents/{incidentId}` if needed). This is not an oversight; it keeps the list endpoint cheap for day-one usability.

#### Error responses

| Status | Condition |
|--------|-----------|
| `401` | Missing or invalid `X-Api-Key` header |

---

### 4. Get incident record

```
GET /incidents/{incidentId}
```

Returns the stored incident record with the timeline assembled at query time from the events collection. Identical response shape to `POST /incidents/reconstruct`. No re-reconstruction — stored metadata and counts are returned as-is; the timeline is assembled fresh from the current window.

#### Error responses

| Status | Condition |
|--------|-----------|
| `401` | Missing or invalid `X-Api-Key` header |
| `404` | Incident not found |

---

### 5. Update incident metadata

```
PATCH /incidents/{incidentId}
```

Metadata-only update — only `severity`, `notes`, and `discoveredBy` are patchable. `window` and `services` remain reconstruct-only (use `POST /incidents/reconstruct` to change them). A `null`/absent field in the request body means "leave unchanged," not "clear the field to null" — see the caveat below. Response shape is identical to `GET /incidents/{incidentId}` — the timeline is re-assembled from the current (unchanged) window at response time, and the AI service is never re-invoked (the stored `ai` value is carried over unchanged).

#### Request body

```json
{
  "severity": "high",
  "notes": "Escalated to on-call after third alert.",
  "discoveredBy": "dan@company.com"
}
```

#### Request fields

| Field | Type | Required | Notes |
|-------|------|----------|-------|
| `severity` | string | ❌ | Metadata — e.g. `low`, `medium`, `high`, `critical`. Omit/`null` to leave unchanged. |
| `notes` | string | ❌ | Metadata — free text. Omit/`null` to leave unchanged. |
| `discoveredBy` | string | ❌ | Metadata — who discovered/is investigating. Omit/`null` to leave unchanged. |

All three fields are optional and independently mergeable — a request with only `severity` set leaves `notes`/`discoveredBy` untouched. A request with none of the three set still succeeds (`200`) and still bumps `updatedAt` — it's treated as a normal, no-op mutation, not an error.

**Known MVP limitation — no explicit null-clear:** because `null`/absent both mean "leave unchanged," there is currently no way to explicitly clear one of these three fields back to `null` via this endpoint or via `POST /incidents/reconstruct`. Send `""` (empty string) instead — this stores a real empty string (a cosmetic clear), not a removed field, since it's a non-null value and therefore passes the merge check. See `dev_notes.md` item **P** for why proper explicit-clear semantics (JSON-Patch-style, or a presence-tracking wrapper type) were deferred rather than built now.

#### Response `200 OK`

Same shape as `GET /incidents/{incidentId}` (see §4) — full incident record with `severity`/`notes`/`discoveredBy` reflecting the merged, persisted values (not the raw request).

#### Error responses

| Status | Condition |
|--------|-----------|
| `401` | Missing or invalid `X-Api-Key` header |
| `404` | Incident not found |

---

### 6. Delete incident

```
DELETE /incidents/{incidentId}
```

Hard-deletes the incident document. Only the `incidents`-collection record is removed — the `events` collection is never touched, since events are immutable and were never tagged with `incidentId` in the first place. The underlying events remain queryable; they're just no longer grouped under that incident record until a fresh `POST /incidents/reconstruct` re-groups them (under a newly generated `incidentId` — the deleted one is unrecoverable, along with any `severity`/`notes`/`discoveredBy` metadata it carried).

No soft-delete — this is irreversible.

#### Response `204 No Content`

Empty body on success.

#### Error responses

| Status | Condition |
|--------|-----------|
| `401` | Missing or invalid `X-Api-Key` header |
| `404` | Incident not found |

---

### 7. Get incident events (full detail)

```
GET /incidents/{incidentId}/events
```

Returns the full event objects for an incident. Loads the incident document, reads its current `window` and `services`, and queries the events collection with those parameters plus any additional filters. Always reflects the current window — even after a window update via reconstruct.

#### Query parameters

| Parameter | Type | Required | Notes |
|-----------|------|----------|-------|
| `type` | string | ❌ | Filter by event type. e.g. `?type=error` |
| `anomaly` | bool | ❌ | Filter by anomaly flag. e.g. `?anomaly=true` |

Both filters can be combined: `?type=error&anomaly=true`

#### Response `200 OK`

```json
{
  "incidentId": "inc-2024-03-15-001",
  "filters": {
    "type": "error",
    "anomaly": true
  },
  "eventCount": 9,
  "events": [
    {
      "id": "evt-001",
      "timestamp": "2024-03-15T14:03:22Z",
      "source": "logs",
      "service": "payment-api",
      "type": "error",
      "message": "QueueDepth exceeded threshold: 847. Expected: <50. Consumer threads stalled.",
      "anomaly": true,
      "ingestedAt": "2024-03-15T14:30:00Z",
      "normalizedAt": "2024-03-15T14:30:01Z"
    }
  ]
}
```

#### Response fields

| Field | Type | Notes |
|-------|------|-------|
| `incidentId` | string | The incident these events belong to |
| `filters` | object | Echo of applied filters. Omitted fields were not filtered on. |
| `eventCount` | int | Count of events returned after filtering |
| `events` | array | Full event objects — see full event fields below |

#### Full event fields

| Field | Type | Notes |
|-------|------|-------|
| `id` | string | Internal event identifier |
| `timestamp` | string (UTC) | Normalized timestamp |
| `source` | string | Event source |
| `service` | string | Service name |
| `type` | string | Normalized event type |
| `message` | string | Full event message |
| `anomaly` | bool \| null | Anomaly flag. `null` when the event was never evaluated — see the `timeline[]` `anomaly` note above; the same reasoning applies here. |
| `ingestedAt` | string (UTC) | When the event was received by the ingestion endpoint |
| `normalizedAt` | string (UTC) | When normalization pipeline ran on this event |

#### Error responses

| Status | Condition |
|--------|-----------|
| `401` | Missing or invalid `X-Api-Key` header |
| `404` | Incident not found |
| `400` | Invalid `anomaly` value (not parseable as bool) |

---

### 8. Reconstruct incident timeline — pull from connector (MVP+)

```
POST /incidents/reconstruct/pull
```

Instructs the system to pull events directly from a configured source connector for the given window, then reconstruct and persist the incident timeline. No events are supplied in the request body — the system fetches them via `IEventSourceConnector`.

This endpoint is separate from `POST /incidents/reconstruct` (push) because the two operations have different validation concerns: push validates event fields, pull validates connector configuration.

**Available at MVP+. Not implemented at POC.**

#### Request body

```json
{
  "incidentId": "inc-2024-03-15-001",
  "window": {
    "start": "2024-03-15T14:00:00Z",
    "end":   "2024-03-15T14:25:00Z"
  },
  "connector": {
    "type": "mongodb",
    "collection": "app-logs"
  },
  "services": ["payment-api", "order-processor"],
  "discoveredBy": "dan@company.com",
  "severity": "high",
  "notes": "Triggered after deploy alert from CI pipeline."
}
```

#### Request fields

| Field | Type | Required | Notes |
|-------|------|----------|-------|
| `incidentId` | string | ❌ | If provided, updates existing record. If omitted, creates new. |
| `window.start` | string (ISO 8601 UTC) | ✅ | Inclusive |
| `window.end` | string (ISO 8601 UTC) | ✅ | Inclusive |
| `connector.type` | enum | ✅ | `mongodb`, `seq`. Additional connector types added in future scaling stages. |
| `connector.collection` | string | ❌ | Target collection name. Defaults to configured default collection if omitted. |
| `services` | string[] | ❌ | Filter pulled events to these services only. If omitted, all services in window are included. |
| `discoveredBy` | string | ❌ | Metadata |
| `severity` | string | ❌ | Metadata |
| `notes` | string | ❌ | Metadata |

#### Response

Same response shape as `POST /incidents/reconstruct`. The caller cannot distinguish whether events were pushed or pulled — the reconstructed timeline is identical in structure regardless of ingestion mode.

#### Error responses

| Status | Condition |
|--------|-----------|
| `401` | Missing or invalid `X-Api-Key` header |
| `400` | Missing window, unparseable timestamps, end before start, unknown connector type, or a pulled event with an unparseable/missing timestamp |
| `404` | `incidentId` provided but not found |
| `422` | A pulled event has an unrecognized `source` value |
| `502` | Connector source unreachable |
| `504` | Connector pull timed out |
| `413` | Pulled batch exceeds the configured `maxItems` cap (default 1000, configurable) — see `dev_notes.md` item **T** for a known pagination-related caveat on busy pull windows |

---

## Notes for implementation

- All timestamps in responses are UTC ISO 8601.
- Events within 500ms of each other should be treated as potentially concurrent — ordering within that threshold is not guaranteed to be meaningful.
- The `anomaly` field on ingested events is optional and for seed/test use only. The ingestion DTO must never require it.
- The `ai` field is always present in the reconstruct response. Before Feature 10 it was always `null`; as of Feature 10, every newly-reconstructed incident gets a real `confident`- or `unavailable`-mode value; as of Feature 11, `humble` is also live (see the `ai` field description above). This keeps the response shape stable across those transitions — no client code needs to change to start receiving real `ai` data.
- Data reaching the AI layer is sanitized by `ISanitizationService` before the LLM call. Sanitization is **best-effort regex-based PII detection, not a completeness guarantee** — it covers email addresses, phone numbers, IP addresses, and secrets/tokens (`Bearer` tokens, `key=`/`token=`/`secret=`-style assignments, common credential prefixes). It does not catch every possible PII shape (e.g. SSNs, credit card numbers, internal hostnames, or generic user identifiers are not currently detected).
- `ISanitizationService.Sanitize` runs on every `POST /incidents/reconstruct` and `/reconstruct/pull` call, immediately before `IIncidentAIService.AnalyzeAsync` (Feature 10) — the LLM never sees unsanitized event data. This endpoint's own `timeline`/`message` fields are still built from the raw, unsanitized events regardless; sanitization only affects what reaches the AI layer, not this endpoint's `timeline` response. As of Feature 11, the AI call is no longer unconditional: the dual-mode gate (see `dev_notes.md` item **X**) evaluates the confident-mode thresholds first and only calls `AnalyzeAsync` (and retrieves context) when they're met — a thin-signal reconstruct resolves to `humble` mode without ever reaching the LLM.
- The `timeline` array in all responses is assembled at request time by querying the events collection. It is never stored on the incident document. The incident document stores metadata and cached counts only.
- Events never carry an `incidentId` field. The relationship between an event and an incident is the reconstruction window query — established at read time, not at ingestion time.
- `GET /incidents/{id}` and `POST /incidents/reconstruct` return the same response shape. This is intentional — clients can re-display a stored incident without calling reconstruct again.
- `POST /incidents/reconstruct` (push) and `POST /incidents/reconstruct/pull` return the same response shape. The caller cannot distinguish ingestion mode from the response.
- The `connector.type` field on the pull endpoint maps directly to an `IEventSourceConnector` implementation resolved at runtime. Adding a new connector type requires no endpoint changes.
- `PATCH /incidents/{incidentId}`'s `null`/absent fields mean "leave unchanged," not "clear the field" — the same limitation was retrofitted onto `POST /incidents/reconstruct`'s update path for `severity`/`notes`/`discoveredBy`. There is currently no way to explicitly clear one of these fields to `null` via either endpoint; send `""` as a workaround. See `dev_notes.md` item **P**.
- `PATCH /incidents/{incidentId}` and `POST /incidents/reconstruct`'s update path both do an unprotected read-modify-write against the incident document — there is no optimistic-concurrency check. A `PATCH` racing a concurrent window-update reconstruct call on the same `incidentId` can silently drop whichever write lands second. Likewise, a `DELETE /incidents/{incidentId}` that lands while a reconstruct call on the same incident is in flight (e.g. during its Anthropic call) is undone: the reconstruct's write is an upsert, so it re-creates the deleted record. Documented, not fixed, at MVP — see `dev_notes.md` item **AE**.
