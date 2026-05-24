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
- [ ] **F** — Define LLM failure response: `ai: { "mode": "unavailable" }` not `ai: null`.
- [ ] **G** — Add `eventId` to `triggerEvent` in the MVP `ai` response schema.
- [ ] **H** — Distinguish `ai: null` (not invoked) from `ai.mode: "unavailable"` (failed).
- [ ] **I** — Add `maxItems: 1000` cap and 413 response to ingest endpoint spec.
- [ ] **D** — LLM context window strategy for large timelines (truncation / anomaly-only / chunked summarization). Decide before Feature 10.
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

## ✅ Locked Decisions

| Decision | Choice | Rationale |
|----------|--------|-----------|
| Backend | ASP.NET Core (.NET) | Primary stack, REST API + pipeline |
| Operational DB | MongoDB Community (Docker) | Free, self-hosted, document model fits event storage |
| Vector DB | Qdrant (Docker) | Free, self-hosted, purpose-built, Python-native SDK for future extraction |
| AI Provider | Anthropic SDK | Dev velocity, large context window for log summarization, behind IIncidentAIService |
| Deployment | Docker / docker-compose | Self-hosted, no vendor lock-in |
| Auth (MVP) | API key | Sufficient threat model at MVP, YAGNI on JWT |
| Frontend | React (Scaling Phase 1) | More marketable than Blazor, API-first until then |
| POC sources | Logs + Deployment events | Most common incident trigger pair |
| MVP sources | + Queue depth metrics | Completes the deploy → queue → downstream triangle |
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
| MVP | 3rd source (queue), AI layer (Anthropic), dual-mode, sanitization, API key auth | 2 weeks |
| Scaling 1 | Qdrant, embeddings, RAG, rule-based anomaly detection, React dashboard | 2 weeks |
| Scaling 2+ | Python microservice extraction, fine-tuned model, Azure deployment | TBD |
