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

### 🟡 Resolve before MVP
- [ ] **E** — Add `GET /incidents` list endpoint to spec (day-one usability).
- [x] **F** — Define LLM failure response: `ai: { "mode": "unavailable" }` not `ai: null`. → resolved: `ai.mode` is a 3-state enum (`confident`/`humble`/`unavailable`); see `design_document.md` §8.
- [x] **G** — Add `eventId` to `triggerEvent` in the MVP `ai` response schema. → resolved, see `design_document.md` §8.
- [x] **H** — Distinguish `ai: null` (not invoked) from `ai.mode: "unavailable"` (failed). → resolved together with F.
- [ ] **I** — Add `maxItems: 1000` cap and 413 response to ingest endpoint spec.
- [x] **D** — LLM context window strategy for large timelines. → resolved: no chunking/map-reduce at MVP, simple config-driven cap (`maxEventsForAnalysis`) prioritizing anomalous events, truncation reported. Chunked/hierarchical summarization deferred to Scaling Phase 1. See `design_document.md` §9.
- [ ] **O** — Define typed exceptions or result type for `IEventSourceConnector` (502 vs 504 distinction).
- [ ] **P** — Add `PATCH /incidents/{id}` for metadata-only updates (severity, notes, discoveredBy).
- [ ] **Q** — Add `DELETE /incidents/{id}` to spec.
- [ ] **R** — Add explicit PII disclaimer to API docs: sanitization is best-effort, not guaranteed.

### 🟢 Resolve before Scaling Phase 1
- [ ] **K** — Define empty window response (200 + empty timeline, incident record still created).
- [ ] **L** — Add `reconstructedAt` + `isStale` flag to incident record.
- [ ] **M** — Define seed loading mechanism (mongo-init script in docker-compose, not application code).
- [ ] **N** — Add API note: `anomaly` flag is unreliable until Scaling Phase 1 assigns it via rule-based detection.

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
**Current decision:** API key via `X-Api-Key` header, value from environment config. MVP scope.
**Do NOT implement JWT early** — no multi-user requirement at MVP (YAGNI).
**Upgrade path:** ASP.NET Core auth pipeline — JWT is additive, not a rewrite, when multi-user access is a real requirement.

---

### 5. Azure Deployment Support
**Current decision:** Docker / docker-compose self-hosted first. No vendor lock-in.
**Add at:** Scaling phase (Azure Container Apps or AKS).
**Note:** MongoDB Atlas and Qdrant Cloud both have free tiers if managed hosting is needed before then.

---

### 6. Additional Pull Connectors — SQL / Generic Log-Table Source
**Action at:** Scaling Phase 1+ (opportunistic, no committed timeline)
**Current thinking:** `IEventSourceConnector` exists to make new connector types cheap. A generic SQL (or NoSQL) log-table connector — for teams that already write structured logs into a database table with a known shape — validates that cheaply, same "no pipeline changes" fit as Mongo and Elasticsearch. Revisit when a concrete team/data shape justifies it; not scheduled.

---

### 7. Queue Broker Integration (RabbitMQ / Azure Service Bus) — Not a Connector
**Action at:** Post Scaling Phase (deprioritized)
**Why it's parked, not scheduled:** Message brokers have no historical record to pull from — `IEventSourceConnector.PullEventsAsync(window, ...)` assumes a source queryable for a past time window, which a live broker isn't. Real integration would require a dedicated background poller/producer (e.g. `RabbitMQPoller`) that continuously samples the broker and pushes events through the existing `/events/ingest` path — not an `IEventSourceConnector` implementation. Architecturally a different feature wearing a similar name, with lower payoff than extending the connector family (doesn't validate or reuse the pull abstraction). Do only if real-broker integration becomes a priority independent of the connector pattern.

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

## ✅ Locked Decisions

| Decision | Choice | Rationale |
|----------|--------|-----------|
| Backend | ASP.NET Core (.NET) | Primary stack, REST API + pipeline |
| Operational DB | MongoDB Community (Docker) | Free, self-hosted, document model fits event storage |
| Vector DB | Qdrant (Docker) | Free, self-hosted, purpose-built, Python-native SDK for future extraction |
| AI Provider | Anthropic SDK — Claude Sonnet 5 | Bounded structured-generation task over a small ordered timeline; near-Opus quality at much lower cost; swappable to Opus with a one-class change behind IIncidentAIService |
| Deployment | Docker / docker-compose | Self-hosted, no vendor lock-in |
| Auth (MVP) | API key | Sufficient threat model at MVP, YAGNI on JWT |
| Frontend | React (Scaling Phase 1) | More marketable than Blazor, API-first until then |
| POC sources | Logs + Deployment events | Most common incident trigger pair |
| MVP sources | + Queue events (error/poison messages, not a depth metric) | Completes the deploy → queue → downstream triangle; discrete-event shape fits existing schema, no numeric field needed yet |
| MVP pull connectors | MongoDB (architecture proof) + Elasticsearch (real prod log store) | Push-only isn't practical for real teams; ES matches what the target audience actually runs |
| Pull connector persistence | Pulled events written through the normal ingestion pipeline (dedup included) before reconstruction | Preserves the re-query-by-window invariant identically for push and pull |
| Incident context retrieval (MVP) | `IIncidentContextRetriever` — static curated corpus, no vector DB | Architecture seam for RAG without Qdrant/embedding infra at MVP; swaps to vector search at Scaling Phase 1 with no call-site changes |
| LLM call location | .NET (not Python microservice) | YAGNI — extract to Python at Scaling Phase 2 |
| Timeline storage | Never embedded in incident document | Assembled at query time from events collection — avoids 16MB limit |
| Event-to-incident relationship | Re-query by window at read time | Events immutable, window mutable, no stale tags |
| Deduplication ownership | Ingestion only — unique compound index | Normalization owns no dedup logic |

---

## ⚠️ Schema Rules — Do Not Violate

### `message` field
Must be a human-readable summary only — not a raw stack trace or extended
error dump. The `message` field is part of the deduplication index. Very long
values risk exceeding MongoDB's 1024-byte index field limit and can cause
false duplicate matches. If extended detail (stack traces, raw payloads) is
needed, store it in a separate optional `detail` field — not in `message`.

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

| Rule | Default Value |
|------|--------------|
| Minimum deployment events in window | 1 |
| Correlation window | 30 minutes |
| Minimum event count | 15 |
| Minimum source diversity | 2 sources |

All conditions must be met for confident mode. Any failure → humble mode.

**Humble mode behaviour:** AI explicitly states what is missing and surfaces the most anomalous event. Never guesses.

---

## 🗓 Stage Summary

| Stage | Focus | Duration |
|-------|-------|----------|
| POC | Ingest → normalize → reconstruct → REST API. 2 sources. No AI, no auth. | 2 weeks |
| MVP | 3rd source (queue events), pull connectors (Mongo + Elasticsearch), AI layer (Sonnet 5, static context retriever), dual-mode, sanitization, API key auth | 2 weeks |
| Scaling 1 | Qdrant, embeddings, RAG, rule-based anomaly detection, React dashboard | 2 weeks |
| Scaling 2+ | Python microservice extraction, fine-tuned model, Azure deployment | TBD |
