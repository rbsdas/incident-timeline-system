# 3rd-Party Readiness — Technical Design

> Working technical spec for the current stage, same category as design docs written
> ahead of individual MVP features. Kept separate from `design_document.md` (which stays
> the stable, consolidated architectural reference) so this in-progress material doesn't
> mix with locked decisions. As each item below ships, fold its relevant pieces into
> `design_document.md`/`api-spec.md` per the Documentation Scope Rule and mark it resolved
> here. See `docs/mvp-3rdparty-readiness-sequencing.md` for status/sequencing and
> `dev_notes.md` Parked Item 4 for the supporting EC2/TLS/domain reasoning this design
> builds on.

---

## 1. Seq Connector

`IConnectorEventMapper` is hard-coupled to `BsonDocument`
(`src/IncidentTimeline.Connectors/Mapping/IConnectorEventMapper.cs`) and can't be reused
for Seq's JSON-over-HTTP shape — no shared BSON/JSON mapping abstraction (`dev_notes.md`
Parked Item 6 already defers a real "mapping profile" layer as its own future item). Seq
gets its own mapping logic, not a shared interface with the Mongo mapper.

**New files** (`src/IncidentTimeline.Connectors/Seq/`):
- `SeqConnectorSettings.cs` — `BaseUrl`, `ApiKey`, `ServicePropertyName` (default
  `"Service"`, see below), `TimeoutSeconds` (default 10). Config section `SeqConnector`,
  secret via `SeqConnector__ApiKey` (same `Section__Key` convention as
  `MongoConnector__*`/`Anthropic__ApiKey`).
- `ISeqApiClient.cs` / `SeqApiClient.cs` — project-owned seam wrapping the raw Seq Events
  API call, same template as `IAnthropicMessagesClient`/`AnthropicMessagesClient` (thin
  interface; adapter deliberately not unit tested — no branching logic — verified via one
  manual smoke test before merge instead). Single method, e.g.
  `Task<string> QueryEventsAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct)`
  returning raw JSON.
- `SeqEventSourceConnector.cs` — implements `IEventSourceConnector.PullEventsAsync`. Calls
  `ISeqApiClient`, deserializes the event array, maps each to `PulledEvent`, then filters
  by `services` client-side in .NET after mapping (see simplification note below).

**Verify before implementing, don't assume from memory:** Seq's exact Events API query
parameters, response JSON shape, and API-key auth header/scope model vary by Seq version —
confirm against the target Seq instance's own `/swagger` docs (or datalust's current
documentation) before writing `SeqApiClient`. Known-stable basics to build from:
self-hostable via the `datalust/seq` Docker image; events carry `Timestamp`, `Level`
(`Verbose`/`Debug`/`Information`/`Warning`/`Error`/`Fatal`), a message (raw
`MessageTemplate` vs. rendered — request rendering if the API supports a `render`-style
flag so `message` isn't left with unfilled `{Placeholder}` tokens), and a `Properties`
collection for anything structured/custom.

**Mapping decisions:**
- `type` ← `Level`, collapsed to this schema's `info`/`warn`/`error`:
  `Verbose`/`Debug`/`Information` → `info`, `Warning` → `warn`, `Error`/`Fatal` → `error`.
- `service` ← `Properties[ServicePropertyName]`. Seq has no built-in "service" field —
  Serilog setups commonly enrich with `SourceContext` (the logging class) or a custom
  property (`Application`, `Service`, etc.), which varies per deployment.
  `ServicePropertyName` is `IOptions`-configurable specifically so this doesn't need a code
  change per customer. **Known limitation, same shape as the Mongo connector's documented
  lowercase-`service`/BSON-date assumptions:** an event whose configured property is
  absent maps to an empty/missing `service`, not an error — flag this in `dev_notes.md`
  alongside the existing Mongo-connector known-limitations note, don't let it silently
  diverge.
- `source` — fixed to `"logs"` (Seq is a logging system; it doesn't carry deployment
  signals).
- `anomaly` — always absent/`null` (Seq has no concept of this field; matches the
  ingestion contract's "optional, ignore if absent" rule already locked in `CLAUDE.md`).
- `detail` ← Seq's `Exception` field, when present. **Never folded into `message`** —
  matches the `message`-field convention (human-readable summary only, part of the dedup
  index; see `dev_notes.md` items W/W.2) and the existing precedent of routing
  stack-trace-shaped content to the separate `Detail` field.

**Pagination — verify, don't assume:** Seq's Events API very likely caps/paginates results
per call (most log-query APIs do, often defaulting to ~100 rows). Confirm the real page
size against the target Seq instance before relying on a window-only pull for anything
beyond small demo windows; if it does paginate, either page through it or explicitly log
this as a `T`-style known limitation (same pattern as the Mongo connector's no-pagination
gap) rather than silently truncating results.

**Simplification for this stage's scope ("doesn't have to be complete"):** query Seq by
time window only (`fromUtc`/`toUtc`), then apply the `services` filter after mapping, in
.NET — rather than building a correct Seq query-language filter expression against a
configurable, possibly-absent property. Avoids depending on getting Seq's filter syntax
exactly right for a property that may not even be a native indexed field. Revisit if
window-only pulls prove too large in practice (same category of concern as the existing
Mongo-connector no-pagination limitation, item T).

**Error handling:** reuses the existing hierarchy — connection failure/DNS/timeout →
`ConnectorUnavailableException` (502); Seq unreachable within `TimeoutSeconds` →
`ConnectorTimeoutException` (504); a malformed/unexpected event JSON shape →
`PulledDocumentFormatException` (400), same as the Mongo mapper's malformed-timestamp
case. No new exception type needed unless Seq's real rate-limit behavior turns out to need
one.

**DI registration** (`Program.cs`, alongside the existing Mongo connector block):
```csharp
builder.Services.Configure<SeqConnectorSettings>(builder.Configuration.GetSection("SeqConnector"));
builder.Services.AddHttpClient<ISeqApiClient, SeqApiClient>();
builder.Services.AddKeyedSingleton<IEventSourceConnector, SeqEventSourceConnector>("seq");
```
`connector.type: "seq"` in `POST /incidents/reconstruct/pull` — no controller change
needed, confirmed by the existing keyed-DI resolver pattern.

**docker-compose (local dev/integration testing only):** add a `seq` service
(`datalust/seq`, `ACCEPT_EULA=Y`, no host port publish beyond what's needed for local
testing) so integration tests and manual verification don't depend on an external Seq
instance.

**Tests** (`tests/IncidentTimeline.Connectors.Tests/`):
- `SeqEventSourceConnectorTests.cs` — unit, mocked `ISeqApiClient`: level→type mapping,
  configurable service-property extraction (present/absent), client-side services
  filtering, malformed JSON → `PulledDocumentFormatException`, `Exception` field →
  `Detail` (never `Message`). Plus, matching the Mongo connector's own coverage bar:
  connection failure → `ConnectorUnavailableException`, timeout within `TimeoutSeconds` →
  `ConnectorTimeoutException`.
- `SeqEventSourceConnectorIntegrationTests.cs` — `[Trait("Category","Integration")]`, real
  HTTP against the compose `seq` service (or `SEQ_CONNECTOR_TEST_URL`/
  `SEQ_CONNECTOR_TEST_API_KEY` env vars), mirroring
  `MongoDbEventSourceConnectorIntegrationTests.cs`'s `IAsyncLifetime` seed/cleanup pattern
  — seed a few structured log events via Seq's ingestion API in `InitializeAsync`, verify
  they come back correctly windowed/mapped.

**Docs to update when this ships (Documentation Scope Rule):** `api-spec.md`'s
`connector.type` enum row (currently `mongodb`-only) gains `seq`; `dev_notes.md` Parked
Item 6 gets a "→ resolved, implemented" note pointing at this section, same pattern as the
Mongo connector's own known-limitations note.

---

## 2. Caddy / TLS Reverse Proxy

Per `dev_notes.md` Parked Item 4: Caddy is the lowest-friction TLS option — a
deployment/infra change, not a code change. No controller/auth code changes in this item.

HTTP-01 only for this pass (covers the EC2 demo and any customer install with inbound
reachability); DNS-01 is a documented, deferred extension point (requires a custom
`xcaddy`-built image per DNS provider, not just a Caddyfile setting). Airgapped customers
and customers with no domain/DNS control are explicitly out of scope — see `dev_notes.md`
Parked Item 4 for the full reasoning trail.

**New files:**
- `Caddyfile` (repo root):
  ```
  {$SITE_DOMAIN:localhost} {
      encode gzip
      handle_path /api/* {
          reverse_proxy api:8080
      }
      handle {
          root * /srv
          try_files {path} /index.html
          file_server
      }
  }
  ```
  `handle_path` strips `/api` before proxying — backend routes stay unchanged. The React
  SPA's fetch base URL is `/api`. `try_files ... /index.html` is the SPA-routing fallback.
  `{$SITE_DOMAIN:localhost}` falls back to Caddy's local/internal cert when no domain is
  set.
- `client/Dockerfile` — multi-stage: `node:20-alpine` build → `caddy:2-alpine` runtime,
  copies the built SPA to `/srv` and the `Caddyfile` in (see §3, React SPA).
- **Placeholder `client/` scaffold** — a minimal `client/package.json` (a no-op `build`
  script that copies a static `index.html` into `dist/`) and a one-line `index.html`,
  shipped as part of *this* item, not the React SPA item. Without this, `client/Dockerfile`'s
  `COPY client/package.json ... / RUN npm ci` fails outright if this item lands before the
  real React app exists. The placeholder makes this item buildable and verifiable
  (`https://localhost` serves *something*) standalone; the React SPA item later replaces
  the placeholder's contents wholesale, with no structural change to the Dockerfile.
- `docker-compose.override.yml.example` (or a Compose profile, e.g.
  `caddy: profiles: ["with-caddy"]`) — makes Caddy optional for local dev. Plain
  `docker-compose up` should never have to route through the proxy; `localhost:5000` is
  already within the documented safe auth scope (`dev_notes.md` Parked Item 4), so local
  iteration shouldn't be forced through TLS.

**`docker-compose.yml` changes:**
- Add a `caddy` service (build context = repo root, `dockerfile: client/Dockerfile`),
  publishing `80:80`/`443:443`, `SITE_DOMAIN` env var, `caddy_data`/`caddy_config` named
  volumes (cert persistence — losing `caddy_data` forces Let's Encrypt re-issuance and
  risks rate limits), `depends_on: api`.
- **Remove `api`'s `ports: "5000:8080"`** — once Caddy fronts it, direct plaintext access
  must go away or TLS is optional, not enforced. (Kept reachable for local dev via the
  Caddy-optional override above, or by temporarily re-adding the port mapping locally.)
- **Remove `mongodb`'s `ports: "27017:27017"`** — unnecessary public exposure; `api`
  already reaches it via the internal `mongodb:27017` DNS name.
- Add `Voyage__ApiKey`, `Qdrant__Host`, `Qdrant__Port` env vars to `api` (see §4, RAG).

**`.github/workflows/deploy.yml`:** no change — `git pull && docker compose up -d --build`
already picks up the new service. Only requirement is the EC2 host's `.env` gaining
`SITE_DOMAIN=<real domain>` (and `VOYAGE_API_KEY` for §4).

**Operational prerequisites (outside the repo):**
- DNS A record for the chosen domain → EC2 public IP, resolving *before* first Caddy
  startup (ACME HTTP-01 challenge needs it live).
- EC2 security group: open 80/443, close 5000/27017.

**Staged pre-domain testing sequence** (increasing fidelity — see `dev_notes.md` Parked
Item 4 for the full reasoning):
1. Skip Caddy, hit the API directly on its exposed port (today's behavior) — validates the
   deploy pipeline only, proves nothing about TLS.
2. Caddy's `tls internal` directive — self-signed via Caddy's own internal CA, works
   against a bare IP, no domain/internet needed; proves the reverse-proxy wiring itself
   works before DNS is even a variable.
3. A free wildcard-IP domain like `nip.io` — a real public domain with zero registration,
   exercising the actual Let's Encrypt HTTP-01 flow end-to-end. Closest dry run to the real
   client-install path — do this before pointing the real domain.
4. Real domain, real cert. Recommend testing with Caddy's staging ACME CA first
   (`{ acme_ca https://acme-staging-v02.api.letsencrypt.org/directory }`) to avoid burning
   Let's Encrypt's real rate limit while iterating, then removing it for the production
   cert.

**Docs to update when this ships:** `dev_notes.md` Parked Item 4's TLS trigger flips to
resolved; `design_document.md` §2's architecture diagram gains Caddy; `api-spec.md`'s Base
URL/Authentication sections need to reflect `https://<domain>/api` replacing the
plaintext-HTTP assumption; `README.md` gains `SITE_DOMAIN` in the `.env` var list.

---

## 3. React SPA

Matches the locked "React, not Blazor" decision, at minimal scope, additive-only (no
backend DTO changes needed — existing DTOs already fit).

**Location:** top-level `client/` (Vite + React + TypeScript) — replaces §2's placeholder
scaffold wholesale.

**Scope (in):** API-key entry (stored `localStorage`, attached as `X-Api-Key`), incident
list (`GET /incidents`), incident detail (`GET /incidents/{id}` — timeline + mode-aware AI
result rendering for confident/humble/unavailable), severity/notes editing
(`PATCH /incidents/{id}`), new-reconstruction form (`POST /incidents/reconstruct`, window +
services against already-ingested events).

**Scope (out, flagged not silently dropped):** no UI for `POST /events/ingest` or
`POST /incidents/reconstruct/pull` — a third party ingests via the API/seed data/connector
directly. Worth a sanity check once the Seq connector exists, since a pull-reconstruct
form may become relevant then.

**Structure:**
```
client/src/
  api/client.ts        // fetch wrapper, base "/api", attaches X-Api-Key, 401 -> clear key + redirect
  api/types.ts         // TS mirrors of IncidentSummaryDto, ReconstructResponse, TimelineEventDto,
                        // EventDetailDto, AIResult (3-mode), ReconstructRequest, PatchIncidentRequest
  auth/ApiKeyContext.tsx, auth/RequireApiKey.tsx
  pages/LoginPage.tsx, IncidentListPage.tsx, IncidentDetailPage.tsx, NewReconstructionPage.tsx
  components/TimelineView.tsx, AIResultPanel.tsx (branches on ai.mode), SeverityNotesForm.tsx
```
DTO field casing: ASP.NET Core's default camelCase `System.Text.Json` applies (no override
in `Program.cs`) — TS types mirror that directly, matching `api-spec.md`.

**Testing:** Vitest + React Testing Library, colocated `*.test.tsx`. Minimum:
`api/client.ts` (header/401 handling), `AIResultPanel` (mode branching), `ApiKeyContext`
(persistence). Full e2e explicitly out of scope for this pass.

**CI:** `.github/workflows/ci.yml` only runs `dotnet test` today — add a `client-test` job
(`actions/setup-node@v4`, `npm ci`, `npm test`, `npm run build`) in the same PR that
introduces the real `client/` app, or a broken React build ships silently.

**Docs to update when this ships:** `dev_notes.md` Locked Decisions/Stage Summary — this
deliberately pulls the React dashboard forward from its documented "Scaling Phase 1" slot
(`design_document.md` §11); `CLAUDE.md`'s "Out of Scope for POC — Do Not Implement Early"
list names "React dashboard (Scaling Phase 1)" verbatim — add a dated note there too, since
CLAUDE.md states it overrides default behavior for any session working this repo.

---

## 4. RAG Pipeline (Qdrant + Voyage AI)

`IIncidentContextRetriever` was designed from day one for a zero-call-site-change swap to
a real vector-backed implementation (`CLAUDE.md`, `design_document.md` both already name
the target class `VectorIncidentContextRetriever`). `ReconstructionService`,
`AnthropicIncidentAIService`, and the dual-mode gate need no changes — only the retriever
implementation and DI registration change.

Rides along in this sprint but isn't itself required for 3rd-party readiness — see
`docs/mvp-3rdparty-readiness-sequencing.md`.

**Embeddings provider: Voyage AI.** Rationale: outperforms OpenAI `text-embedding-3-large`
by 14% and Cohere `embed-v4` by 8.2% on NDCG@10 across Voyage's own 29-dataset RTEB
benchmark; $0.06/$0.02 per 1M tokens with a 200M-token free allowance, comfortably covers
this stage's scale; acquired by MongoDB (Feb 2025, ~$220M) with the standalone API and free
tier preserved — a relevant alignment given this project already runs on MongoDB, though
not a reason to swap Qdrant for Atlas Vector Search. Fully abstracted behind
`IEmbeddingsClient` below, so this is a one-class swap later if needed, same pattern as
`IIncidentAIService`.

**4.1 — `docker-compose.yml`:** new `qdrant` service (`qdrant/qdrant:v1.12.1`, pinned like
`mongo:7.0`), `qdrant_data` volume, no host port publish (internal-only, `api` reaches it
at `qdrant:6334`).

**4.2 — Embeddings seam** (`src/IncidentTimeline.Sanitization/`):
- `Services/IEmbeddingsClient.cs` —
  `Task<IReadOnlyList<float>> EmbedAsync(string text, VoyageInputType inputType, CancellationToken ct)`,
  `enum VoyageInputType { Query, Document }`.
- `Services/VoyageEmbeddingsClient.cs` — thin `HttpClient`-based adapter (verify at
  implementation time whether an official Voyage .NET SDK exists; otherwise hand-roll via
  `System.Text.Json` against `POST https://api.voyageai.com/v1/embeddings`). Deliberately
  not unit tested (no branching), one manual smoke test before merge — same rule as
  `AnthropicMessagesClient`.
- `Configuration/VoyageSettings.cs` — `ApiKey`, `Model` (default `voyage-3.5`),
  `VectorDimensions` (must match Qdrant collection creation), `TimeoutSeconds`. Config
  section `Voyage`, secret via `Voyage__ApiKey`.
- Registration: `builder.Services.AddHttpClient<IEmbeddingsClient, VoyageEmbeddingsClient>();`

**4.3 — Vector store seam:**
- `Services/IQdrantVectorStoreClient.cs` wrapping the `Qdrant.Client` NuGet (`QdrantClient`
  has no mockable interface, same situation as `AnthropicClient`): `EnsureCollectionAsync`,
  `UpsertAsync(pointId, vector, payload)`, `SearchAsync(queryVector, limit)`.
- `Configuration/QdrantSettings.cs` (`Host`, `Port`, `TimeoutSeconds`), config section
  `Qdrant`.
- Qdrant point IDs must be UUID/`u64` — derive a deterministic v5 GUID from the string
  `incidentId`, keep the original string in the payload.
- **Known gap, same shape as existing item AB:** `QdrantClient` is registered as a
  singleton reused across concurrent `ReconstructAsync` calls, with concurrency safety
  assumed but not tested — identical unaddressed risk to `AnthropicClient`/item AB. Add a
  matching `dev_notes.md` note when this ships rather than leaving it unmentioned.

**4.4 — `VectorIncidentContextRetriever`** implements both `IIncidentContextRetriever` and
a new `IIncidentCorpusIndexer` (`Task IndexAsync(string incidentId, string summary, CancellationToken ct)`)
— one class, shared deps, avoids duplicate DI wiring.
`Configuration/VectorContextRetrieverSettings.cs`: `CollectionName` (default
`incident-summaries`), `MaxResults` (default 3, matches `StaticContextRetrieverSettings`),
`MinSimilarityScore` (default 0.5 — real vector search always returns *something*, unlike
Static's `score > 0` filter; this default is heuristic and unvalidated against real usage,
same honest caveat this codebase already applies to other heuristic thresholds, e.g.
`dev_notes.md` Parked Item 10's sanitization length thresholds).

**Replace, don't coexist, with `StaticIncidentContextRetriever`:** the architecture was
documented as a hard swap, not an A/B fallback, and the new retriever's own never-throws
contract already degrades to empty on outage — a static fallback adds no real resilience.
Delete `StaticIncidentContextRetriever.cs` and its test file; its 6-entry corpus isn't
lost, it moves into the bootstrap seeder below. **This is a confirmed decision, not a
default to silently execute** — deletes a working, currently-tested component; call it out
explicitly when this item is picked up for implementation.

**DI changes in `Program.cs`** (replacing the current `StaticIncidentContextRetriever`
registration):
```csharp
builder.Services.Configure<VoyageSettings>(builder.Configuration.GetSection("Voyage"));
builder.Services.AddHttpClient<IEmbeddingsClient, VoyageEmbeddingsClient>();
builder.Services.Configure<QdrantSettings>(builder.Configuration.GetSection("Qdrant"));
builder.Services.AddSingleton<IQdrantVectorStoreClient, QdrantVectorStoreClient>();
builder.Services.Configure<VectorContextRetrieverSettings>(builder.Configuration.GetSection("VectorContextRetriever"));
builder.Services.AddSingleton<VectorIncidentContextRetriever>();
builder.Services.AddSingleton<IIncidentContextRetriever>(sp => sp.GetRequiredService<VectorIncidentContextRetriever>());
builder.Services.AddSingleton<IIncidentCorpusIndexer>(sp => sp.GetRequiredService<VectorIncidentContextRetriever>());
builder.Services.AddSingleton<QdrantCorpusSeeder>();
```

**4.5 — Query-vs-stored text asymmetry** (the trickiest design point in this item):
retrieval happens *before* the AI call, so there's no summary yet for the current
incident, but stored corpus entries are real `AIResult.Summary` text. Resolution: use
Voyage's `input_type` parameter, built for exactly this case —
- Query side: embed a compact synthetic description built from `SanitizedTimeline.Events`
  — the already-redacted, post-`ISanitizationService` data, never `ReconstructedTimeline`
  (`input_type: query`): services involved, event-type counts, up to 5 capped
  error/anomalous message excerpts (same length-capping precedent as
  `AnthropicSettings.MaxDetailCharsForAnalysis`). This is the first time sanitized data
  flows to a vendor beyond Anthropic — the compiler-enforced `SanitizedTimeline` type
  boundary covers this call (interface signature takes `SanitizedTimeline`), same
  guarantee as the existing `IIncidentContextRetriever` contract.
- Stored side: embed the real `AIResult.Summary` (`input_type: document`) — safe by
  construction, since `Summary` only ever exists on a `Confident`-mode result, itself only
  producible from `AnalyzeAsync(SanitizedTimeline, ...)`. This leg isn't compiler-enforced
  the way the query side is (`IndexAsync` takes a bare `string summary`), so it's a
  call-graph guarantee, not a type-system one — worth knowing, not worth a wrapper type at
  this scope.

**4.6 — Bootstrap seed:** new `Infrastructure/QdrantCorpusSeeder.cs`, called from
`Program.cs` after `app.Build()` alongside the existing
`MongoDbIndexInitializer.InitializeAsync()` call. Ensures the collection exists, skips
already-seeded points (checked via 6 deterministic UUIDs), embeds+upserts the relocated
static corpus otherwise. Non-fatal on failure (log + continue) — mirrors the
Anthropic-blank-key precedent, not the fatal `ApiKey`-blank one, since a retriever that
degrades to empty on a bad seed is a safe state.

**4.7 — Write path:** in `ReconstructionService.ReconstructAsync`, **after**
`await incidentRepository.UpsertAsync(incident, cancellationToken)` succeeds — if
`incident.Ai?.Mode == AIMode.Confident && incident.Ai.Summary is not null`, call a new
`IIncidentCorpusIndexer corpusIndexer` dependency's
`IndexAsync(incident.IncidentId, incident.Ai.Summary, cancellationToken)`, using the
persisted values, not request-time locals. Wrapped in its own try/catch (never-throws at
the call site — an indexing failure must not fail the reconstruct response, and must not
happen before the incident is actually committed to Mongo). This is a new step in
`ReconstructAsync` itself, not inside `AttemptConfidentAnalysisAsync` (that method stays
scoped to "retrieval + AI call" per the existing `dev_notes.md` item X rationale). Run
inline/synchronous — consistent with this codebase's simplicity bias; `AnalyzeAsync` is
already a blocking network call on this path.

**4.8 — Fix a known gap while touching this code:** `dev_notes.md` item Z already flags
that `AttemptConfidentAnalysisAsync`'s catch (`ex is not OperationCanceledException`) is
looser than `AnthropicIncidentAIService.AnalyzeAsync`'s
(`when (!cancellationToken.IsCancellationRequested)`), and says whoever builds the real
vector retriever should tighten it. Apply the tighter guard to both the existing catch and
the new retriever/indexer catches in this change.

**4.9 — Tests:**
- `VectorIncidentContextRetrieverTests.cs` (mocked `IEmbeddingsClient`/
  `IQdrantVectorStoreClient`): retrieval maps to `ReferenceIncident` with populated
  `Similarity`; embed/search failure degrades to empty; `MaxResults`/`MinSimilarityScore`
  respected; cancellation still propagates (exercises the Z-gap fix); **retrieval passes
  `VoyageInputType.Query`, indexing passes `VoyageInputType.Document`** — the §4.5
  asymmetry needs its own explicit assertion, not just implicit coverage via the other
  cases.
- `QdrantCorpusSeederTests.cs`: unit (skip-if-seeded logic, mocked; and: embeddings/Qdrant
  call throwing during seed → logged, app startup still succeeds — the actually
  load-bearing safety property, not just the idempotency check) +
  `[Trait("Category","Integration")]` against real Qdrant/Voyage (`QDRANT_TEST_URL`,
  `VOYAGE_TEST_API_KEY` env vars, same pattern as
  `MONGO_CONNECTOR_TEST_CONNECTION_STRING`).
- `ReconstructionServiceTests.cs`: new test proving a confident-mode success calls
  `IIncidentCorpusIndexer.IndexAsync` once with the right args (the persisted
  `incident.IncidentId`/`incident.Ai.Summary`, per the corrected §4.7); a negative test
  proving `IndexAsync` is **not** called for humble or unavailable results; and that an
  indexer throwing doesn't affect the reconstruct response.
- `VoyageEmbeddingsClient`/`QdrantVectorStoreClient`: deliberately not unit tested (thin
  adapters) — one manual smoke test each, documented in the PR.

**Docs to update when this ships:** `dev_notes.md`'s `IIncidentContextRetriever` MVP row
updates to `VectorIncidentContextRetriever`, plus a note matching item AB for
`QdrantClient` concurrency; `design_document.md` §9 (AI layer) needs the vector-retriever
swap documented; `CLAUDE.md`'s "Do Not Implement Early" list names
"Qdrant / RAG / vector embeddings (Scaling Phase 1)" verbatim — add a dated note there too.

---

## Sequencing note: item AA before this item's own smoke test

`dev_notes.md` item AA (confident-mode never run against the real Anthropic API) should be
verified **standalone, before this item's Voyage/Qdrant work begins** — a plain
confident-mode reconstruct against the real Anthropic API, with nothing else involved. If
the live Anthropic integration has a real bug, better to isolate it before two more
untested external integrations (Voyage, Qdrant) are layered on the same code path —
otherwise a failure is hard to attribute to the right cause. This item's own manual smoke
test still separately exercises the Voyage/Qdrant adapters once AA is already known-good.

---

## Cross-cutting: not part of any single item above

**Item AE (PATCH/reconstruct concurrency race):** TLS changes the network trust boundary,
not the concurrency one — AE is about two engineers editing the same incident
concurrently, independent of whether traffic is encrypted. Whether it still needs to stay
deferred depends on how many concurrent users the third party actually has — worth a
direct question to whoever the third party is before go-live, not decided here.

**Rate limiting:** none exists today (no `AddRateLimiter` in `Program.cs`). Once this is
genuinely internet-facing with a real domain, a leaked key or a buggy retry loop can run up
real Anthropic *and* Voyage costs with no cap. `Microsoft.AspNetCore.RateLimiting`
(fixed-window, per-IP or global) is the recommended fast-follow — explicitly out of scope
for this stage, not silently forgotten.

**Pre-launch checklist** (assemble after Caddy/TLS, React SPA, and RAG all land): DNS
resolves → EC2 security group updated → `.env` has all four keys (`SITE_DOMAIN`,
`VOYAGE_API_KEY`, `ANTHROPIC_API_KEY`, `API_KEY`) → standalone real confident-mode
reconstruct closing AA (no RAG involved) → separate real confident-mode reconstruct
smoke-testing the RAG item's Voyage/Qdrant adapters → confirm a real (non-staging) Let's
Encrypt cert issued → decide item AE based on actual third-party team size → confirm
rate-limiting deferral is a conscious, communicated choice.

## Verification

- `dotnet test` (existing suite, `Category!=Integration`) must stay green after the RAG
  item's DI changes — run before and after to isolate regressions.
- `dotnet test --filter Category=Integration` against a local `docker-compose up`
  (mongodb + qdrant + api) for the new integration tests.
- `cd client && npm run build && npm test` for the React SPA.
- Local end-to-end: `docker-compose up` (with `SITE_DOMAIN` unset, so Caddy uses
  `localhost`) → confirm `https://localhost` serves the React app, `/api/incidents`
  proxies through, login/list/detail/PATCH/new-reconstruction flows work against seeded
  data.
- First, standalone: one manual confident-mode reconstruct against the real Anthropic API
  alone (no Seq/Voyage/Qdrant) — closes item AA in isolation. Then, separately: one manual
  confident-mode reconstruct against the full Anthropic + Voyage + Qdrant stack,
  smoke-testing the untested adapters, before considering the RAG item done.
- Production: after DNS/security-group changes, verify `https://<domain>/api/incidents`
  from an external network (not the EC2 host itself) returns `401` without a key and `200`
  with one, confirming Caddy's TLS path actually replaces the old plaintext one rather than
  running alongside it.
