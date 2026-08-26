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
- `message` ← the rendered Seq message, capped at a fixed length
  (`SeqConnectorSettings.MaxMessageChars`) with a `"…[truncated]"` marker on
  cut — CLAUDE.md's `message`-field rule (short, human-readable, part of the
  dedup index key) applies here more literally than to any other connector,
  since Serilog/Seq setups routinely interpolate large structured data
  directly into the rendered message template, not just into `Exception`.
  **v1 accepts the data loss on truncation, same treatment as item W:**
  routing the overflow into `detail` was considered but dropped — `detail`
  has no producer anywhere in the ingestion pipeline today (`IngestEventDto`
  has no `Detail` field, `IngestionService.Map` never sets `IncidentEvent.Detail`,
  `PulledEvent` has no `Detail` field either — see `dev_notes.md` item **AG**,
  discovered during this item's implementation), so wiring it through would be
  new cross-project scope beyond this connector, not a Seq-local addition.
  Truncated content is simply discarded for v1.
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
- `detail` — **v1 leaves this unset for Seq-pulled events**, same as every other connector
  today (see item **AG**). Seq's `Exception` field could map here later (never into
  `message`, per the `message`-field convention — see `dev_notes.md` items W/W.2), but
  capturing it isn't needed for a working connector, and doing so now would require the
  cross-project `Detail`-plumbing work item AG describes, not just a Seq-side change. See
  "For Later" below.

**Pagination — accepted known limitation for v1, not solved now:** Seq's Events API very
likely caps/paginates results per call (most log-query APIs do, often defaulting to ~100
rows). v1 assumes a single call returns everything in the window — document this
immediately as a known limitation (same treatment as item T for the Mongo connector's
no-pagination gap), rather than spending implementation time verifying/handling it before
shipping a working connector. Confirm the real behavior against the target Seq instance
once real usage surfaces whether it matters.

**Simplification for this stage's scope ("doesn't have to be complete"):** query Seq by
time window only (`fromUtc`/`toUtc`), then apply the `services` filter after mapping, in
.NET — rather than building a correct Seq query-language filter expression against a
configurable, possibly-absent property. Avoids depending on getting Seq's filter syntax
exactly right for a property that may not even be a native indexed field. Revisit if
window-only pulls prove too large in practice (same category of concern as the existing
Mongo-connector no-pagination limitation, item T).

**Error handling:** reuses the existing hierarchy — connection failure/DNS →
`ConnectorUnavailableException` (502); Seq unreachable within `TimeoutSeconds` →
`ConnectorTimeoutException` (504); a malformed/unexpected event JSON shape →
`PulledDocumentFormatException` (400), same as the Mongo mapper's malformed-timestamp
case. A Seq **authentication failure (401/403)** — a misconfigured/revoked `ApiKey` — also
maps to `ConnectorUnavailableException` (502) rather than a new exception type: from the API
caller's perspective it's equally unactionable (they don't control `SeqConnector:ApiKey`),
and this matches item O's and this section's own bias against growing the hierarchy
speculatively. `SeqApiClient` logs the real HTTP status and response body server-side only;
the response surfaced to the caller stays the existing generic connector-unavailable
message, matching `AnthropicIncidentAIService.DescribeFailure`'s redaction discipline (raw
detail never reaches the caller-facing `Reason`/error body). No new exception type needed
unless Seq's real rate-limit behavior turns out to need one.

**`TimeoutSeconds` enforcement:** unlike the Mongo connector (which links a
timeout-based `CancellationTokenSource` because the Mongo driver doesn't go through
`HttpClient`), Seq's HTTP-based client enforces it via the typed `HttpClient`'s own
`Timeout`, set in `ConfigureHttpClient` off `SeqConnectorSettings.TimeoutSeconds` (see DI
registration below). `HttpClient.Timeout` firing throws a `TaskCanceledException` wrapping a
`TimeoutException` as `InnerException`, even when the caller's own `CancellationToken` wasn't
triggered — `SeqEventSourceConnector` must check `ex.InnerException is TimeoutException`
(not `cancellationToken.IsCancellationRequested`) to map that case to
`ConnectorTimeoutException`, otherwise letting real caller cancellation propagate unchanged
— the same caller-vs-self-timeout distinction `MongoDbEventSourceConnector` already makes.

**DI registration** (`Program.cs`, alongside the existing Mongo connector block):
```csharp
builder.Services.Configure<SeqConnectorSettings>(builder.Configuration.GetSection("SeqConnector"));
builder.Services.AddHttpClient<ISeqApiClient, SeqApiClient>()
    .ConfigureHttpClient((sp, client) =>
    {
        var settings = sp.GetRequiredService<IOptions<SeqConnectorSettings>>().Value;
        client.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
    });
builder.Services.AddKeyedSingleton<IEventSourceConnector, SeqEventSourceConnector>("seq");
```
`connector.type: "seq"` in `POST /incidents/reconstruct/pull` — no controller change
needed, confirmed by the existing keyed-DI resolver pattern.

**docker-compose (local dev/manual testing only):** add a `seq` service (`datalust/seq`,
`ACCEPT_EULA=Y`, no host port publish beyond what's needed for local testing) so manual
verification doesn't depend on an external Seq instance. **Real-instance gotcha found during
the manual smoke test (not knowable from the API docs alone):** newer Seq server versions
refuse to start at all without either `SEQ_FIRSTRUN_ADMINPASSWORD` or
`SEQ_FIRSTRUN_NOAUTHENTICATION` set on first run — the container crash-loops with
`InvalidOperationException: No default admin password was supplied` otherwise. Set
`SEQ_FIRSTRUN_NOAUTHENTICATION: "True"` alongside `ACCEPT_EULA` (local dev/testing only,
same as `ACCEPT_EULA` itself — a real deployment would set an admin password instead).

**Tests** (`tests/IncidentTimeline.Connectors.Tests/`):
- `SeqEventSourceConnectorTests.cs` — unit, mocked `ISeqApiClient`: level→type mapping,
  configurable service-property extraction (present/absent), client-side services
  filtering, malformed JSON → `PulledDocumentFormatException`, connection failure →
  `ConnectorUnavailableException`, timeout (mocked `ISeqApiClient` throwing a
  `TaskCanceledException` wrapping `TimeoutException`) → `ConnectorTimeoutException` distinct
  from real caller cancellation, auth failure (401/403) → `ConnectorUnavailableException`,
  `message` under the length cap → passed through unchanged, `message` over the cap →
  truncated with marker (overflow discarded, per item AG). This is `SeqEventSourceConnector`'s
  own logic (mapping, filtering, error translation) — real branching logic, stays fully
  covered regardless of what's trimmed elsewhere.
- `ISeqApiClient`/`SeqApiClient` — **v1 trim:** no automated integration test suite (no
  docker-compose-backed `IAsyncLifetime` seed/cleanup against a real Seq instance). Same
  exemption this codebase already gives `AnthropicMessagesClient` (thin HTTP adapter, no
  branching logic) — verify with one manual smoke test against a real Seq instance before
  merge instead. See "For Later" below. **Manual smoke test passed 2026-08-24** against a
  real `datalust/seq:latest` container: 10 CLEF-posted test events
  (`seed/seq_smoke_test_events.clef`, covering all five Seq levels, both services, a
  missing-`Service`-property event, and a message padded past `MaxMessageChars`) pulled
  correctly end-to-end via `POST /incidents/reconstruct/pull` with `connector.type: "seq"` —
  level collapsing, service extraction (including the empty-string case), message
  truncation with the marker, `source`/`anomaly` fixed values, and dedup on re-pull
  (`eventCount` stayed 10, not 20, on a second pull of the same window) all confirmed
  against real HTTP/JSON, not just mocks. Also confirmed the `/api/events` response shape
  (bare JSON array, `Properties` as `[{Name,Value}]`, `RenderedMessage` field name) matches
  `SeqEventDto`/`SeqPropertyDto` exactly, validating the earlier source-level verification
  against `datalust/seq-api`.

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
- `client/Dockerfile` — multi-stage: `node:20-alpine` build → `caddy:2.11.4-alpine` runtime,
  copies the built SPA to `/srv` and the `Caddyfile` in (see §3, React SPA). **Pinned to a
  specific patch, not the floating `2-alpine`/`latest` tag** — same discipline as
  `mongo:7.0`/`qdrant/qdrant:v1.12.1` elsewhere in this doc, for reproducible builds and to
  keep any change in Caddy's automatic-HTTPS/ACME behavior an explicit, reviewed bump rather
  than something that silently rides in on an unrelated redeploy. **Bump deliberately, not
  automatically:** re-pin periodically by hand (or via Dependabot/Renovate if one gets
  configured for this repo later) rather than reverting to a floating tag to "auto-get"
  security fixes — Alpine-based images currently have a known gap where OS-level CVE patches
  lag behind a docker-library rebuild regardless of which specific tag is pinned, so a
  deliberate, reviewed bump is the more honest fix either way. **Sequencing
  note (revised):** this item now lands *after* the React SPA item (§3) — see
  `mvp-3rdparty-readiness-sequencing.md` for the reordering rationale — so `client/` already
  contains the real Vite build by the time this Dockerfile is written. No placeholder
  scaffold is needed; `COPY client/package.json ... / RUN npm ci` targets the real app
  directly.
- `docker-compose.override.yml.example` — copy to `docker-compose.override.yml`
  (gitignored) to restore direct `:5000` access and drop `caddy`, for developers who
  prefer that over TLS during local iteration. **Decided 2026-08-25: override file, not
  a Compose profile** — `caddy` is always-on in the base `docker-compose.yml`, so EC2's
  `git pull && docker compose up -d --build` needs no `deploy.yml`/`.env` change to start
  it. This does **not** require a domain either way: `SITE_DOMAIN` unset falls back to
  Caddy's own local self-signed cert (`{$SITE_DOMAIN:localhost}` below), so plain
  `docker-compose up` with no override file already serves `https://localhost` with zero
  domain/DNS involved — the override file's only purpose is restoring the old
  *unencrypted* direct-port path for those who want to skip TLS entirely, not making a
  domain available.

**`docker-compose.yml` changes:**
- Add a `caddy` service (build context = repo root, `dockerfile: client/Dockerfile`),
  publishing `80:80`/`443:443`, `SITE_DOMAIN` env var, `caddy_data`/`caddy_config` named
  volumes (cert persistence — losing `caddy_data` forces Let's Encrypt re-issuance and
  risks rate limits), `depends_on: api`.
- **`SITE_DOMAIN: ${SITE_DOMAIN:-localhost}`, not bare `${SITE_DOMAIN}` (fixed
  2026-08-25):** Compose interpolates an unset `${SITE_DOMAIN}` to an *explicit* empty
  string rather than leaving the container's env var absent, which defeated the
  Caddyfile's own `{$SITE_DOMAIN:localhost}` default (that placeholder only fires on a
  truly-absent variable) and crash-looped `caddy` on the documented zero-config path. The
  default now lives at the Compose layer, which is the layer that actually sees "unset" —
  see `dev_notes.md`'s Caddy/TLS post-merge fix note for the full failure mode.
- `healthcheck:` on `caddy` — `wget --spider http://127.0.0.1:2019/config/` against
  Caddy's admin API (deliberately `127.0.0.1`, not `localhost`: Alpine's musl resolver
  tries `::1` first and Caddy's admin listener is IPv4-only, so `localhost` connects
  nowhere and false-fails the check even when Caddy is healthy). Gives `docker compose ps`
  and orchestration an automated signal instead of requiring a log read to notice a
  crash loop.
- **Remove `api`'s `ports: "5000:8080"`** — once Caddy fronts it, direct plaintext access
  must go away or TLS is optional, not enforced. (Kept reachable for local dev via the
  Caddy-optional override above, or by temporarily re-adding the port mapping locally.)
- **Remove `mongodb`'s `ports: "27017:27017"`** — unnecessary public exposure; `api`
  already reaches it via the internal `mongodb:27017` DNS name.
- RAG (§4) is sequenced after this item, not in parallel (decided 2026-08-25) —
  its own `docker-compose.yml`/env-var changes land in a separate, later PR with
  nothing to coordinate here.
- **Known gap, not blocking:** `caddy`'s `depends_on: api` (Compose default, no
  `condition: service_healthy`) only waits for the container to start, not for
  Kestrel to actually be listening — the same pre-existing gap `api`'s own
  `depends_on: [mongodb, seq]` already has. Caddy's `reverse_proxy` self-heals
  (transient `502`s until the upstream binds), so this doesn't block the item,
  but it's worth naming explicitly now that direct port access — the fallback
  that previously masked slow API startup — is going away.

**`.github/workflows/deploy.yml`:** no change — `git pull && docker compose up -d --build`
already picks up the new service. Only requirement is the EC2 host's `.env` gaining
`SITE_DOMAIN=<real domain>` (and `VOYAGE_API_KEY` for §4). **Confirmed safe under the
override-file decision above** — `caddy` is always-on in the base compose file, so no
`COMPOSE_PROFILES` or other flag is needed for it to start on EC2.

**CI:** `.github/workflows/ci.yml` gains a `caddy-validate` job — `docker compose config`
(with `SITE_DOMAIN=localhost` supplied) to catch Compose/YAML errors, plus a live smoke
test (fixed 2026-08-25, replacing an earlier `docker build`-only step that proved the
image builds but never that it runs): `docker compose up -d --build` with `SITE_DOMAIN`
**deliberately left unset**, wait on the `caddy` healthcheck, then `curl -sk -f
https://localhost/`. Matching the real default path here — not the CI-convenient
`SITE_DOMAIN=localhost` case — is what would have caught the `SITE_DOMAIN`-unset crash
loop described in `dev_notes.md` before it ever reached EC2. Matches the precedent the
React SPA item already set with its own `client-test` CI job.

**Testing:** this item introduces no C#/TypeScript application code — `Caddyfile`,
`client/Dockerfile`, and the `docker-compose.yml` changes are infrastructure
configuration, not a testable component under `CLAUDE.md`'s Testing Rules in the xUnit/
Vitest sense. That exemption is narrower than it originally read, though: the
`SITE_DOMAIN`-unset bug above shipped specifically because nothing — not the manual
sequence below, not the original CI job — actually exercised the unset-variable path
before merge, so the CI job now carries a real automated regression check for it (see
CI above) even though it isn't an xUnit/Vitest project. Beyond that automated check,
still verified via the staged manual testing sequence below and the shared
`## Verification` section's local/production e2e checks — the same exemption category
already applied to
`SeqApiClient`/`VoyageEmbeddingsClient` (thin adapters, no branching logic), extended
here to "no application code at all."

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

**Location:** top-level `client/` (Vite + React + TypeScript), built from scratch. **Ships
before Caddy/TLS (§2), not after** — see `mvp-3rdparty-readiness-sequencing.md` for the
reordering rationale; §2's Dockerfile targets this app once it already exists, so there's no
placeholder scaffold to replace.

**Local dev — no CORS:** `client/vite.config.ts` adds a dev-server proxy
(`server.proxy: { '/api': 'http://localhost:5000' } }`) so `api/client.ts`'s `"/api"`-relative
base works identically against the real backend in dev and against Caddy in production, with
**no `AddCors`/`UseCors` change in `Program.cs`** — a deliberate choice to keep this item's
backend footprint at zero.

**Scope (in), v1 trimmed to read-only:** API-key entry (stored in `sessionStorage`, attached
as `X-Api-Key`), incident list (`GET /incidents`), incident detail (`GET /incidents/{id}` —
timeline + mode-aware AI result rendering for confident/humble/unavailable).
**`sessionStorage`, not `localStorage`, deliberately:** this key is a single shared bearer
credential for the entire backend (no per-user scoping, no server-side revocation — see
`dev_notes.md` Parked Item 4), so anything that persists it indefinitely (`localStorage`)
widens an XSS/dependency-compromise exposure window to "until someone manually rotates the
key." `sessionStorage` clears on tab close, trading a small UX cost (re-enter the key next
session) for bounding that exposure to the current tab's lifetime — reasonable given this v1
has no CSP or dependency-audit step yet. Revisit toward `localStorage` (or a real
session/cookie model) only if real third-party usage shows the re-entry friction actually
matters.

**Scope (out, flagged not silently dropped):** severity/notes editing
(`PATCH /incidents/{id}`) and the push-reconstruction form
(`POST /incidents/reconstruct`) — both deferred to "For Later" below, per the "ship v1,
iterate" direction; a third party uses the API directly for these in the meantime. Also
no UI for `POST /events/ingest` — same reasoning.

**Shipped 2026-08-26 — pull-reconstruct screen:** `NewReconstructionPage`
(`client/src/pages/NewReconstructionPage.tsx`), targeting
`POST /incidents/reconstruct/pull` specifically, not the push endpoint above. This is
the "sanity check ... once the Seq connector exists" flagged when v1 shipped — the
product's real deployment model is on-demand pull only (nothing is ingested until
someone investigates a window), so a push-only form would reconstruct an empty
timeline in practice. Source is Seq-only in the UI (the backend's `connector.type` enum
also lists `mongodb`, but that connector is an architecture-proof demo against a
hand-seeded instance, not a real customer source — see `dev_notes.md`'s Stage Summary).
The SPA is no longer strictly read-only as of this change — it now issues one write
call. `POST /incidents/reconstruct` (push) and `POST /events/ingest` remain without a
screen; a third party still uses the API directly for those.

**`LoginPage` — validate-then-store, not store-then-try:** on submit, `LoginPage` fires a
real `GET /incidents` with the entered key *before* saving anything to `ApiKeyContext`/
`sessionStorage`. A `401` shows an inline "invalid key" error on the form itself and stores
nothing; only a successful response stores the key and redirects to `IncidentListPage`. This
was deliberately chosen over the alternative (store immediately, let the first real page's
fetch fail and bounce back via `api/client.ts`'s existing 401 handler) because that
alternative gives no visible reason for the bounce — the user just lands back on the login
screen with no explanation. No new endpoint needed; this reuses `GET /incidents` purely as a
validation probe.

**Structure:**
```
client/
  vite.config.ts      // dev-server proxy: '/api' -> http://localhost:5000 (no backend CORS needed)
  src/
    api/client.ts        // fetch wrapper, base "/api", attaches X-Api-Key, 401 -> clear key + redirect
    api/types.ts         // TS mirrors of IncidentSummaryDto, ReconstructResponse, TimelineEventDto,
                          // EventDetailDto, AIResult (3-mode)
    auth/ApiKeyContext.tsx, auth/RequireApiKey.tsx   // ApiKeyContext persists to sessionStorage
    pages/LoginPage.tsx, IncidentListPage.tsx, IncidentDetailPage.tsx
    components/TimelineView.tsx, AIResultPanel.tsx (branches on ai.mode)
```
DTO field casing: ASP.NET Core's default camelCase `System.Text.Json` applies (no override
in `Program.cs`) — TS types mirror that directly, matching `api-spec.md`.

**Visual reference:** [ITS SPA Mockup](https://claude.ai/code/artifact/db747795-7669-496e-94db-a068efee35fc)
— a Claude Design canvas covering `LoginPage` (including the invalid-key error state),
`IncidentListPage`, and `IncidentDetailPage` (with a tweak to preview all three
`AIResultPanel` modes: confident/humble/unavailable). Plain, unbranded UI — IBM Plex
Sans/Mono, one blue accent for interactive elements, red reserved for anomalies/errors/
critical severity — deliberately not the Broadsheet reference design (see "For Later"),
which is parked as a future visual-polish pass, not this item's v1 scope. Layout/spacing
shown there is a starting point, not a locked spec.

**Testing:** Vitest + React Testing Library, colocated `*.test.tsx`. Minimum:
`api/client.ts` (header/401 handling), `AIResultPanel` (mode branching), `ApiKeyContext`
(persistence, `sessionStorage`), `TimelineView` (renders events in chronological order —
render-layer analog of CLAUDE.md's Testing Rules backend invariant "events returned in
chronological order"). Full e2e explicitly out of scope for this pass.

**CI:** `.github/workflows/ci.yml` only runs `dotnet test` today — add a `client-test` job
(`actions/setup-node@v4`, `npm ci`, `npm test`, `npm run build`) in the same PR that
introduces the real `client/` app, or a broken React build ships silently.

**Docs to update when this ships (Documentation Scope Rule):** this deliberately pulls the
React dashboard forward from its documented "Scaling Phase 1" slot, which is a locked
decision in three places — all three need a dated note, not just one:
- `CLAUDE.md`'s Locked Decisions table, `Frontend` row (`React at Scaling Phase 1 — not
  Blazor`), **and** its "Out of Scope for POC — Do Not Implement Early" list, which names
  "React dashboard (Scaling Phase 1)" verbatim — CLAUDE.md states it overrides default
  behavior for any session working this repo, so both mentions need updating, not just the
  list.
- `design_document.md` §3 Locked Decisions row (`Frontend | React — Scaling Phase 1`).
- `design_document.md` §11's Scaling Phase 1 feature table (`#18 React dashboard`) — mark
  delivered early via this item, matching the phrasing `dev_notes.md`'s Stage Summary
  already uses ("React dashboard delivered early via the 3rd-Party Readiness stage's React
  SPA").
- `dev_notes.md` Locked Decisions/Stage Summary (already phrased this way — verify it stays
  accurate once this ships).

---

## 4. RAG Pipeline (Qdrant + Voyage AI)

`IIncidentContextRetriever` was designed from day one for a zero-call-site-change swap to
a real vector-backed implementation (`CLAUDE.md`, `design_document.md` both already name
the target class `VectorIncidentContextRetriever`). `ReconstructionService`,
`AnthropicIncidentAIService`, and the dual-mode gate need no changes — only the retriever
implementation and DI registration change.

Rides along in this sprint but isn't itself required for 3rd-party readiness — see
`docs/mvp-3rdparty-readiness-sequencing.md`.

**v1 trim:** ships real retrieval (Qdrant + Voyage) **and** the write path that grows the
corpus from this customer's own real incidents (§4.7) — that's the actual differentiated
value, not a fixed set of generic examples. What's cut instead is the **bootstrap seed**
(originally §4.6, migrating `StaticIncidentContextRetriever`'s 6-entry corpus into
Qdrant) — reconsidered, not just deferred: those entries aren't from this customer's own
systems, so surfacing them as "similar past incidents" risks reading as irrelevant or
even undermining trust, for real implementation cost (a full seeder class, UUID
idempotency tracking, its own tests). RAG context is already documented as purely
supplementary (`design_document.md` §9 — the dual-mode gate and deterministic pipeline
are what prevent bad output, not RAG), and an empty `referenceIncidents` is an
already-valid, already-documented response state. v1 starts cold — Qdrant has nothing
until the first real confident-mode incident lands — and grows from there. See "For
Later" for the full reasoning on why the seed corpus is questioned, not just postponed.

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

**4.4 — `VectorIncidentContextRetriever`** implements **both** `IIncidentContextRetriever`
and a new `IIncidentCorpusIndexer` (`Task IndexAsync(string incidentId, string summary, CancellationToken ct)`)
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
Delete `StaticIncidentContextRetriever.cs` and its test file. **Its 6-entry corpus is
retired, not migrated** — see the v1 trim note above and "For Later" for why. **This is a
confirmed decision, not a default to silently execute** — deletes a working,
currently-tested component; call it out explicitly when this item is picked up for
implementation.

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
- Stored side: embed the real `AIResult.Summary` (`input_type: document`), via the write
  path below (§4.7) — safe by construction, since `Summary` only ever exists on a
  `Confident`-mode result, itself only producible from `AnalyzeAsync(SanitizedTimeline, ...)`.
  This leg isn't compiler-enforced the way the query side is (`IndexAsync` takes a bare
  `string summary`), so it's a call-graph guarantee, not a type-system one — worth
  knowing, not worth a wrapper type at this scope.

**4.6 — Collection creation only, no corpus seed:** `IQdrantVectorStoreClient.EnsureCollectionAsync`
called once at startup (`Program.cs`, alongside the existing
`MongoDbIndexInitializer.InitializeAsync()` call) — that's the entire v1 scope here, no
dedicated seeder class. Non-fatal on failure (log + continue), same precedent as the
Anthropic-blank-key case, not the fatal `ApiKey`-blank one — a collection that doesn't
exist yet just means retrieval/indexing degrade to their own never-throws empty-result
paths until it does. The collection starts empty; §4.7 is the only thing that ever
populates it. (The original design here migrated `StaticIncidentContextRetriever`'s
6-entry corpus into Qdrant via a dedicated `QdrantCorpusSeeder` class — cut for v1, see
the trim note above and "For Later.")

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
- No dedicated seeder test file needed — `EnsureCollectionAsync` at startup failing
  non-fatally is covered by the same manual-smoke-test exemption as
  `VoyageEmbeddingsClient`/`QdrantVectorStoreClient` below, not a separate automated test.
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
reconstruct closing AA (no RAG involved) → two further real confident-mode reconstructs
smoke-testing the RAG item's write-then-retrieve path (see Verification below — one run
alone can't prove retrieval works, since v1 starts with an empty Qdrant collection) →
confirm a real (non-staging) Let's Encrypt cert issued → decide item AE based on actual
third-party team size → confirm rate-limiting deferral is a conscious, communicated
choice.

---

## For Later

> Deferred per the "ship v1, get feedback, iterate" direction — not dropped, tracked here
> so nothing silently disappears. Revisit once real third-party usage surfaces which of
> these actually matter.

**Seq Connector:**
- Full automated integration test suite (`SeqEventSourceConnectorIntegrationTests.cs`,
  docker-compose `seq` service + `IAsyncLifetime` seed/cleanup) — v1 ships with unit tests
  (mocked `ISeqApiClient`) plus one manual smoke test for `SeqApiClient` itself, same
  exemption pattern as `AnthropicMessagesClient`.
- `Exception` field → `Detail` mapping — v1 leaves Seq's stack-trace-shaped exception data
  uncaptured.
- Pagination handling — v1 assumes Seq's Events API returns all matching events in one
  call, documented as a known limitation from day one (same treatment as item T for the
  Mongo connector), not silently discovered later.

**React SPA:**
- Severity/notes `PATCH` editing form.
- Push-reconstruction form (`POST /incidents/reconstruct` via the UI) — a third party
  uses the API directly for this in the meantime. The pull variant
  (`POST /incidents/reconstruct/pull`) shipped 2026-08-26 — see §3.

**RAG — considered and probably not needed, not just postponed:**
- **The bootstrap corpus seed** (migrating `StaticIncidentContextRetriever`'s 6-entry
  corpus into Qdrant). Real reasons to question this, not just defer it: those entries
  aren't from any given customer's own systems, so surfacing them as "similar past
  incidents" risks reading as irrelevant, or worse, undermining trust in the feature —
  worse than the already-valid, already-documented "no reference incidents" empty state.
  RAG context is explicitly supplementary (`design_document.md` §9 — the dual-mode gate
  and deterministic pipeline are what prevent bad output, not RAG), so an empty corpus
  during cold-start doesn't break anything it's supposed to prevent. Real implementation
  cost (a full seeder class, UUID idempotency tracking, its own tests) for a benefit
  that's genuinely in question. **Revisit only if real usage shows the cold-start gap
  actually hurts adoption** — don't build this speculatively.

**RAG — genuinely deferred (would help, just not required for v1):**
- Chunking/hierarchical summarization for large timelines (already deferred in the
  original MVP design, carried forward here).
- Validating `MinSimilarityScore`/`VectorDimensions` defaults against a real corpus.
- The `AB`-shaped `QdrantClient` concurrency gap (documented, not tested — same posture as
  existing item AB).

**Caddy/TLS** (already documented as deferred, not new — listed here for one findable
place): DNS-01 support, airgapped customers, customers with no domain/DNS control — see
`dev_notes.md` Parked Item 4.

**Cross-cutting** (already listed above, repeated here for findability): rate limiting,
item AE's concurrency-race fix.

---

## Verification

- `dotnet test` (existing suite, `Category!=Integration`) must stay green after the RAG
  item's DI changes — run before and after to isolate regressions.
- **No new automated `Category=Integration` tests in v1** — both the Seq connector and RAG
  items trimmed their integration suites down to unit tests plus manual smoke tests (see
  "For Later"). The local `seq`/`qdrant` docker-compose services still exist to support
  those manual smoke tests, just not an automated `IAsyncLifetime` suite against them.
- `cd client && npm run build && npm test` for the React SPA.
- Local end-to-end: `docker-compose up` (with `SITE_DOMAIN` unset, so Caddy uses
  `localhost`) → confirm `https://localhost` serves the React app, `/api/incidents`
  proxies through, login/list/detail flows work against seeded data.
- Manual smoke tests: `SeqApiClient` against a real Seq instance;
  `VoyageEmbeddingsClient`/`QdrantVectorStoreClient` against real Voyage/Qdrant.
- **RAG needs two confident-mode reconstructs to fully verify, not one** — since v1 starts
  with an empty Qdrant collection (no seed corpus): first, standalone, one manual
  confident-mode reconstruct against the real Anthropic API alone (no Seq/Voyage/Qdrant) —
  closes item AA in isolation. Then one confident-mode reconstruct against the full stack
  to prove the write path indexes correctly (Qdrant should now have one point). Then a
  **second** confident-mode reconstruct (a different incident, ideally with an overlapping
  service/type) to prove retrieval actually finds the first one — the first full-stack run
  alone can't prove retrieval works, since there was nothing to retrieve yet when it ran.
- Production: after DNS/security-group changes, verify `https://<domain>/api/incidents`
  from an external network (not the EC2 host itself) returns `401` without a key and `200`
  with one, confirming Caddy's TLS path actually replaces the old plaintext one rather than
  running alongside it.
