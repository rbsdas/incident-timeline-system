# Incident Timeline System — Architecture

> Living document. Update as stages are completed and decisions evolve.

---

## Overview

The system is a .NET backend service that ingests logs, deployment signals, and queue events from multiple sources, normalizes and sorts them chronologically, and exposes the result via REST API as a clear incident story.

The core metric is **Time to Root Cause (TTRC)** — replacing manual multi-system log-hunting with a single auditable chronological view.

---

## Diagram

<!-- Place architecture.html or architecture.svg here when viewed outside GitHub -->
<!-- On GitHub this section renders from the description below -->

The full interactive diagram is in `architecture.html` in this folder.

---

## Pipeline — Layer by Layer

### Data sources

Three event sources feed the system. Two are active at POC, the third is added at MVP.

| Source | POC | MVP | Events |
|--------|-----|-----|--------|
| Logs | ✅ | ✅ | `info`, `warn`, `error` — application log lines |
| Deployment signals | ✅ | ✅ | `deploy_start`, `deploy_complete` — CI pipeline events |
| Queue depth metrics | ❌ | ✅ | Queue depth readings over time — third source completing the deploy → queue → downstream triangle |

### Ingestion

The system supports two ingestion modes. Both feed into the same normalization pipeline — the source of events is transparent to everything downstream.

**Push ingestion (POC+)** — the caller POSTs a batch of events directly to the ingestion endpoint. Simple, works well for seed data, CI pipeline webhooks, and programmatic ingestion. Active at POC.

**Pull ingestion (MVP+)** — the system fetches events directly from a configured source via `IEventSourceConnector`. The caller specifies a connector type and window; the system does the fetching. The first implementation is a MongoDB connector — querying the `events` collection directly. Future connector types (Azure Blob Storage, RabbitMQ, flat file) are additive — no pipeline changes required.

The two modes have separate endpoints (`POST /incidents/reconstruct` for push, `POST /incidents/reconstruct/pull` for pull) because they have different validation concerns: push validates event fields, pull validates connector configuration.

**Deduplication happens at ingestion, not normalization.** Before persisting each event, ingestion checks for an exact match on `timestamp + source + service + message` via a unique compound MongoDB index. Duplicate events are silently dropped and counted in the `duplicatesDropped` field of the ingest response. This handles the common real-world cases — log shipper retries on network failure, CI pipeline re-triggers, multiple shippers tailing the same file, manual re-ingestion of the seed dataset. Normalization owns no deduplication logic.

### Normalization pipeline

Two operations run in sequence on every ingested event:

- **UTC normalization** — all timestamps are parsed and converted to UTC. This eliminates timezone ambiguity as a source of incorrect ordering. Events with timestamps within a configurable threshold (default 500ms) are flagged as potentially concurrent rather than strictly ordered, to account for NTP clock skew across distributed services.
- **Source and type tagging** — each event is tagged with its source (`logs`, `deployment`, `queue`) and a normalized type value. This is what allows the reconstruction layer to reason about events from different systems in a uniform way.

### Reconstruction

Queries the `events` collection by incident window (start/end timestamps) and optional service filter, sorts chronologically, and assembles the ordered timeline. This is the core value-delivery step — the output of reconstruction is the incident story.

**The reconstruction pipeline is fully deterministic.** Given the same inputs, it always produces the same output. This is non-negotiable: post-incident reviews require evidence, and that evidence must be reproducible.

### ISanitizationService

A domain service — not ASP.NET Core HTTP middleware — that sits at the boundary between the deterministic pipeline and the AI layer. Called explicitly in the reconstruction pipeline immediately before `IIncidentAIService.AnalyzeAsync`. Operates on typed objects: `ReconstructedTimeline` in, `SanitizedTimeline` out. The type distinction makes it impossible to accidentally pass an unsanitized timeline to the LLM — the compiler enforces the sanitization step.

At POC it is a passive stub — registered via DI, logs what it would strip, no real scrubbing. At MVP it implements regex-based redaction across 4 categories — email addresses, phone numbers, IP addresses, and secrets/tokens (Bearer tokens, `key=`/`token=`/`secret=`-style assignments, common credential prefixes) — replacing matches with a category placeholder before any data leaves the infrastructure. Best-effort, not a completeness guarantee; SSN/credit-card, internal hostnames, and generic user identifiers were considered and deferred (see `dev_notes.md` Parked Item 10).

The sanitization layer is a product feature, not just a safeguard. Enterprise customers require data residency guarantees, and positioning it as a named, configurable pipeline component demonstrates architectural maturity.

---

## Storage

### events collection

Stores raw ingested events. **Immutable once written** — events are never updated after ingestion. Events never carry an `incidentId` field — the relationship between an event and an incident is established at query time by the reconstruction window, not by a stored tag.

Two indexes:
- `{ timestamp: 1, service: 1 }` — reconstruction window queries
- `{ timestamp: 1, source: 1, service: 1, message: 1 }` unique — deduplication at ingestion

The `anomaly` field is present in the seed dataset for testing purposes only. In production no caller will know which events are anomalous at ingestion time — that is what the system surfaces. The ingestion DTO treats `anomaly` as optional and ignores it if absent.

### incidents collection

Stores incident metadata and cached counts, keyed on `incidentId`. **Does not store a timeline array** — the timeline is assembled at query time by re-querying the events collection using the incident's stored window and services filter. This avoids MongoDB's 16MB document size limit and keeps the storage model simple.

`incidentId` is the stable primary key, fully decoupled from the time window. The window is a mutable field — engineers refine windows during investigation without creating duplicate incident records.

**Key design decision — event-to-incident relationship:** `GET /incidents/{id}/events` works by loading the incident document, reading its current `window` and `services`, and querying the events collection with those parameters. It always reflects the current window, even after a window update.

**Key design decision — incident identity:** the time window is not a stable identity for an incident. A DevOps engineer investigating a live incident will often widen or shift the window as they learn more — that is the same incident, not a new one. The reconstruct endpoint accepts an optional `incidentId`; if provided it updates the existing record rather than creating a new one. Known gap: reconstruction and persistence are not atomic. The incident is read, the AI call runs (up to 30s), and then the full document is upserted with no concurrency check. Concurrent writers to the same incident are therefore last-write-wins, and a `DELETE` during the AI call is undone by the upsert. See `dev_notes.md` item **AE**.

Metadata fields (`discoveredBy`, `severity`, `notes`, etc.) live on the incident record, not on individual events.

---

## REST API

Four endpoints at POC, plus three MVP additions for incident lifecycle management:

**POST /events/ingest** — batch ingest of mixed events from any source combination.

**POST /incidents/reconstruct** — reconstruct a chronological timeline for a given window, persist the result as an incident record, return the full timeline JSON and assigned `incidentId`.

**GET /incidents** (MVP) — list every stored incident as a lean summary (no timeline, no per-incident events re-query). No pagination at MVP.

**GET /incidents/{id}** — retrieve a stored incident record with timeline assembled at query time.

**PATCH /incidents/{id}** (MVP) — metadata-only update (`severity`/`notes`/`discoveredBy`). `window`/`services` remain reconstruct-only.

**DELETE /incidents/{id}** (MVP) — hard-delete an incident record. Never touches the events collection, since events are immutable and never tagged with `incidentId`.

**GET /incidents/{id}/events** — full event detail for an incident with optional `type` and `anomaly` filters.

**Authentication (MVP)** — every endpoint above sits behind a single shared API key gate: a custom ASP.NET Core `AuthenticationHandler` checks the `X-Api-Key` header on every request via `AddAuthorization`'s `FallbackPolicy`, ahead of any controller logic. Scoped to localhost/single-machine deployment (no TLS); see `dev_notes.md` Parked Item 4.

The API response makes the boundary between deterministic and AI-generated fields explicit (at MVP+). Consumers can choose to display only the deterministic timeline and ignore the AI summary — for example in a post-incident review context where AI-generated conclusions are not acceptable as evidence.

---

## AI layer — MVP+

The AI layer operates strictly as a **presentation and acceleration layer** on top of the reconstructed timeline. It compresses and interprets — it does not reconstruct.

The LLM receives a clean, sanitized, chronologically ordered timeline — not raw logs. Sanitization is performed by `ISanitizationService` immediately before the LLM call. This is the key design decision that makes AI output trustworthy: the model reasons over a well-structured story, not heterogeneous noise.

### Dual-mode behaviour

| Mode | Trigger | Behaviour |
|------|---------|-----------| 
| **Confident** | All conditions met: 1+ deployment event, 15+ events across 2+ sources, within 30-minute correlation window | Produces root cause hypothesis with explicit reasoning |
| **Humble** | Any condition fails | Explicitly states what is missing, surfaces the most anomalous event, never guesses |

Designing explicitly for humble mode is as important as the confident mode. A system that always produces an answer regardless of signal quality creates false confidence at exactly the moment when an engineer needs to trust their tools.

### IIncidentAIService interface

The LLM provider is hidden behind a single interface in the .NET backend. At MVP the implementation uses the Anthropic SDK. Swapping to OpenAI or Azure OpenAI is a single class change — no architectural impact.

---

## Scaling path

| Stage | Addition | Notes |
|-------|----------|-------|
| Scaling Phase 1 | Qdrant vector store, embedding pipeline, RAG over historical incidents | Root cause hypotheses improve over time as incident history accumulates |
| Scaling Phase 1 | Rule-based anomaly detection | Deterministic statistical flagging — std deviation thresholds, error rate jumps |
| Scaling Phase 1 | React dashboard | Read-only incident timeline viewer |
| Scaling Phase 2 | Python microservice extraction | `qdrant-client` and `sentence-transformers` are Python-native; RAG logic extracts cleanly via `IIncidentAIService` HTTP client |
| Scaling Phase 2+ | Azure deployment | Container Apps or AKS; MongoDB Atlas and Qdrant Cloud free tiers available |
