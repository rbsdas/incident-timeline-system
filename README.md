# Incident Timeline System

A .NET backend service that reconstructs a clear, chronological incident story from logs, deployment signals, and queue events — replacing the manual multi-system log-hunting that DevOps engineers do today during production incidents.

Submit a time window, get back a single ordered timeline. No more switching between tools mid-incident.

---

## Requirements

- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (or Docker Engine + docker-compose)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) — only needed if running outside Docker

---

## Run

Create a `.env` file in the repo root first — the API won't start without it:

```
API_KEY=<any string you choose — required, the app won't start without it>
ANTHROPIC_API_KEY=<your Anthropic key — optional, AI analysis returns "unavailable" without it>
SEQ_API_KEY=<your Seq API key — optional, leave blank for a fresh local `seq` container, which has no auth configured by default>
SITE_DOMAIN=<your domain, e.g. incidents.example.com — optional, falls back to Caddy's local self-signed cert (serving `https://localhost`) when unset>
```

`.env` is gitignored; never commit it. (Same convention documented in `CLAUDE.md`:
`dotnet user-secrets` for local Development runs outside Docker, a `Section__Key` env
var — here, `API_KEY`/`ANTHROPIC_API_KEY` via `.env` — everywhere else.)

```bash
docker-compose up
```

By default this puts [Caddy](Caddyfile) in front of everything — the API and SPA are
served over TLS at `https://localhost` (Caddy's local self-signed cert when
`SITE_DOMAIN` is unset, a real Let's Encrypt cert when it's set), with the API reachable
at `https://localhost/api/...`. `api` and `mongodb` no longer publish ports directly, so
plain `http://localhost:5000` is **not** reachable this way — see
`docs/mvp-3rdparty-readiness-design.md` §2.

For local iteration without TLS (e.g. to run the curl examples below exactly as
written), copy the override file first to restore direct `:5000` access and skip
starting Caddy:

```bash
cp docker-compose.override.yml.example docker-compose.override.yml
docker-compose up
```

The API will then be available at `http://localhost:5000`.  
MongoDB is not published to the host either way — reachable only inside the compose
network at `mongodb:27017` (uncomment the Mongo block in the override file to change
that).

To switch back to the default TLS-via-Caddy setup, delete (or rename) `docker-compose.override.yml`
and re-run `docker-compose up` — it's gitignored, so there's nothing to revert in git.

To stop:

```bash
docker-compose down
```

---

## Authentication

Every endpoint requires an `X-Api-Key` header — a request missing it, or presenting the
wrong value, gets `401 Unauthorized`. The expected value is whatever you set `API_KEY`
to in `.env` (Docker) or `ApiKey:Key` to via `dotnet user-secrets` (local Development
outside Docker). All example commands below assume this header is set.

---

## Load the seed dataset

The seed dataset contains 32 realistic events across two services (`payment-api`, `order-processor`) representing a deployment-triggered incident: deploy at 14:03 → queue spike → cascading errors → downstream SLA breaches → recovery by 14:15.

**Push** — wrap the seed array in the required request envelope:

```bash
curl -X POST http://localhost:5000/events/ingest \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: <your API_KEY>" \
  -d "{\"events\": $(cat seed/seed_events.json)}"
```

A successful response returns the count of ingested events and any duplicates dropped:

```json
{ "ingested": 32, "duplicatesDropped": 0 }
```

Running the same command a second time will return `"ingested": 0, "duplicatesDropped": 32` — deduplication is handled automatically at ingestion.

**Pull (MVP+)** — system fetches events directly from a configured source:

```bash
curl -X POST http://localhost:5000/incidents/reconstruct/pull \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: <your API_KEY>" \
  -d '{
    "window": { "start": "2024-03-15T14:00:00Z", "end": "2024-03-15T14:25:00Z" },
    "connector": { "type": "mongodb", "collection": "app-logs" }
  }'
```

---

## Reconstruct an incident timeline

```bash
curl -X POST http://localhost:5000/incidents/reconstruct \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: <your API_KEY>" \
  -d '{
    "window": {
      "start": "2024-03-15T14:00:00Z",
      "end":   "2024-03-15T14:25:00Z"
    },
    "discoveredBy": "your-name"
  }'
```

The response returns a structured incident story with a generated `incidentId`. Pass that ID in subsequent calls to refine the window without creating a new incident record.

To narrow by service:

```bash
curl -X POST http://localhost:5000/incidents/reconstruct \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: <your API_KEY>" \
  -d '{
    "incidentId": "inc-001",
    "window": {
      "start": "2024-03-15T14:00:00Z",
      "end":   "2024-03-15T14:25:00Z"
    },
    "services": ["payment-api"]
  }'
```

---

## Project structure

```
/
├── src/
│   ├── IncidentTimeline.Api/            # ASP.NET Core entry point, controllers, API key auth
│   ├── IncidentTimeline.Core/           # Shared domain models (dependency-free)
│   ├── IncidentTimeline.Connectors/     # IEventSourceConnector — pull-based event sources (MongoDB)
│   ├── IncidentTimeline.Ingestion/      # Ingestion endpoint, deduplication, DTOs
│   ├── IncidentTimeline.Normalization/  # UTC normalization, source/type tagging
│   ├── IncidentTimeline.Reconstruction/ # Timeline assembly, incident records
│   └── IncidentTimeline.Sanitization/   # PII scrubbing, Anthropic AI integration
├── tests/
│   ├── IncidentTimeline.Api.Tests/
│   ├── IncidentTimeline.Connectors.Tests/
│   ├── IncidentTimeline.Ingestion.Tests/
│   ├── IncidentTimeline.Normalization.Tests/
│   ├── IncidentTimeline.Reconstruction.Tests/
│   └── IncidentTimeline.Sanitization.Tests/
├── seed/
│   └── seed_events.json                # 32-event POC incident scenario
├── scripts/
│   └── mongo-init.js                   # Loads the seed dataset into MongoDB on container start
├── docs/
│   ├── design_document.md              # Architecture, schemas, API contract, build stages
│   ├── api-spec.md                     # Full REST API specification
│   └── dev_notes.md                    # Locked decisions and parked items
├── .github/
│   └── workflows/
│       ├── ci.yml                      # dotnet build + test + compose config validation on every push
│       ├── caddy-smoke.yml             # Live Caddy/compose smoke test — PRs into main only, path-filtered
│       └── deploy.yml                  # Deploy to the demo EC2 instance on merge to main
├── Caddyfile                           # TLS reverse proxy config — /api/* to the backend, SPA fallback otherwise
├── docker-compose.override.yml.example # Copy to bypass Caddy for local dev (restores direct :5000 access)
├── CLAUDE.md                           # Claude Code context
├── docker-compose.yml
└── README.md
```

---

## Current stage

The **POC** pipeline — ingestion → normalization → reconstruction → REST API — is
complete. **MVP work is landing incrementally on top of it**:

- API key authentication (`X-Api-Key` header, required on every endpoint)
- Incident list/patch/delete endpoints, alongside reconstruct
- `ISanitizationService` — full PII scrubbing (email, phone, IP, secrets/tokens) before
  any data reaches an external service
- `IIncidentAIService` — real Anthropic-backed incident analysis (Claude Sonnet 5),
  never blocking reconstruction if the AI call is unavailable
- `IIncidentContextRetriever` — a curated corpus of similar past incidents, injected
  into the AI prompt

Still no frontend. See `docs/design_document.md` for the full roadmap.

---

## Deployment & CI/CD

Two GitHub Actions workflows automate testing and deployment:

- **`.github/workflows/ci.yml`** — runs `dotnet build` + `dotnet test` on every push to
  every branch. Excludes tests tagged `[Trait("Category", "Integration")]` (e.g. the
  MongoDB connector's integration tests), since those need a live MongoDB instance this
  workflow doesn't provision — matches the testing rule that unit tests must not depend
  on a running database.
- **`.github/workflows/deploy.yml`** — on merge to `main` (or manually via
  `workflow_dispatch`), SSHes into a running instance and redeploys with
  `git pull && docker compose up -d --build`. Skips doc-only changes (`**.md`,
  `docs/**`) — nothing to redeploy for those.

The instance this currently deploys to is the author's own personal AWS EC2 dev/demo
instance — used for interview/portfolio purposes, not the product's actual deployment
model. The real target for this product is **self-hosted at the customer's own site**
(see `docs/product_brief.md`): organizations are generally reluctant to send log data
containing PII to a third-party host, so production deployments are expected to run
entirely inside the customer's own network via `docker-compose`, same as local dev.

---

## Documentation

| Document | Purpose |
|----------|---------|
| [`docs/architecture.md`](docs/architecture.md) | Architecture reference — pipeline, storage model, AI layer design, scaling path |
| [`docs/architecture.html`](docs/architecture.html) | Interactive architecture diagram |
| [`docs/api-spec.md`](docs/api-spec.md) | Full REST API specification with request/response schemas |
| [`docs/design_document.md`](docs/design_document.md) | Consolidated design reference — all decisions, schemas, and build stages |
| [`docs/product_brief.md`](docs/product_brief.md) | Problem, audience, and differentiators |
| [`docs/dev_notes.md`](docs/dev_notes.md) | Locked decisions, parked items, pre-implementation review checklist |
| [`CLAUDE.md`](CLAUDE.md) | Claude Code context — locked decisions, schema rules, testing rules |

---

## Design partners

If your team manages .NET production environments and investigates incidents manually today, feedback on real incident scenarios is welcome. Open an issue or start a discussion.
