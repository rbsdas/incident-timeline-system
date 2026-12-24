# Incident Timeline System

A .NET backend service that reconstructs a clear, chronological incident story from logs, deployment signals, and queue events — replacing the manual multi-system log-hunting that DevOps engineers do today during production incidents.

Submit a time window, get back a single ordered timeline. No more switching between tools mid-incident.

For a shorter write-up of the design decisions and test coverage, see the [case study](docs/ITS-Case-Study.md).

---

## Why self-hosted

ITS is meant to run inside the customer's own network, not as a hosted SaaS:

- **Logs contain PII.** Production logs routinely include emails, IPs, tokens and customer identifiers. Organizations are generally unwilling to ship that data to a third-party host just to investigate an incident.
- **The whole stack is one `docker-compose up`.** MongoDB, the API, the React UI, Seq and the Caddy TLS proxy all run as containers you own. There is no cloud-specific dependency and no vendor lock-in.
- **The only outbound call is optional.** AI root-cause analysis calls the Anthropic API, but only when `ANTHROPIC_API_KEY` is set. Even then, the timeline first passes through `ISanitizationService`, which redacts emails, phone numbers, IP addresses and credentials. Without a key, everything else works and the AI panel reports `unavailable`.

The author's AWS EC2 instance (see [Deployment & CI/CD](#deployment--cicd)) is a personal dev/demo box, not the product's deployment model.

---

## Architecture

```mermaid
flowchart LR
    PUSH[Push clients] -->|POST /events/ingest| ING
    SEQ[(Seq, HTTP API)] -->|Seq connector| PULL
    SRC[(MongoDB source collection, proof of abstraction)] -->|MongoDB connector| PULL
    PULL[Pull reconstruct] --> ING
    ING[Ingestion + Normalization] --> EV[(MongoDB: events)]
    EV --> REC[Reconstruction]
    REC --> SAN[Sanitization] --> GATE{Signal-quality gate}
    GATE -->|pass| AI[Anthropic Claude] --> GROUND{Grounding check}
    GATE -->|fail| HUMBLE[Humble result, no LLM call]
    REC --> INC[(MongoDB: incidents)]
    UI[React SPA] -->|X-Api-Key| CADDY[Caddy, TLS] --> API[ASP.NET Core API]
```

- **Ingestion** validates events, normalizes timestamps to UTC and removes duplicates through a unique MongoDB index. Events are immutable once stored.
- **Reconstruction** is rule-based and deterministic. An incident stores only its time window and service filter, and the timeline is re-queried from the events collection on every read.
- **AI is a presentation layer on top, never part of the reconstruction.** A pre-call gate skips the LLM when the signal is too thin, and a post-call check rejects any answer that cites an event not in the timeline.

---

## Quick start

```bash
echo "API_KEY=choose-any-string" > .env
docker-compose up
```

On Windows PowerShell, create the file with `Set-Content` instead, because `>` there writes UTF-16:

```powershell
Set-Content -Path .env -Value "API_KEY=choose-any-string" -Encoding ascii
docker-compose up
```

Open `https://localhost` (accept the local self-signed certificate) and log in with the `API_KEY` value. Full options are under [Run](#run) below.

---

## Requirements

- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (or Docker Engine + docker-compose)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) — only needed if running the backend outside Docker
- [Node.js 20](https://nodejs.org/) — only needed for frontend development outside Docker (`cd client && npm run dev`)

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

`docker-compose up` also starts [Seq](https://datalust.co/seq) for structured log
aggregation, browsable at `http://localhost:8081`. It's a pull-connector data source
(`connector.type: "seq"` on `POST /incidents/reconstruct/pull`, see `docs/api-spec.md`
§8) — not required for the walkthrough below.

---

## Web UI

A React SPA (`client/`) — login, incident list, incident detail with the AI analysis
panel, and a "New Reconstruction" pull screen (`POST /incidents/reconstruct/pull`,
Seq-only) — is served alongside the API. Reachable at `https://localhost` (or your
`SITE_DOMAIN`) by default, or wherever the API itself is reachable if you're running the
override file. Log in with the same `API_KEY` value used for the header-based endpoints
above. Editing severity/notes and the push-reconstruct form aren't in this v1 — see
`docs/mvp-3rdparty-readiness-design.md` §3.

For frontend-only iteration against a directly-running API (`cd src/IncidentTimeline.Api
&& dotnet run`, or the override-file Docker path above):

```bash
cd client
npm install
npm run dev
```

`vite.config.ts` proxies `/api` to `http://localhost:5000` in dev. Tests:
`npm test` (Vitest + React Testing Library, colocated `*.test.tsx` files).

---

## Authentication

Every endpoint requires an `X-Api-Key` header — a request missing it, or presenting the
wrong value, gets `401 Unauthorized`. The expected value is whatever you set `API_KEY`
to in `.env` (Docker) or `ApiKey:Key` to via `dotnet user-secrets` (local Development
outside Docker). All example commands below assume this header is set.

> **Base URL for the examples below:** they use `http://localhost:5000`, which is only
> reachable with the override file (see [Run](#run)) or with `dotnet run`. On the default
> `docker-compose up` path, Caddy fronts the API, so swap the base URL for
> `https://localhost/api`. Add `-k` while you're on Caddy's local self-signed cert. For
> example: `curl -k -X POST https://localhost/api/events/ingest ...`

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
├── client/                              # React SPA — login, incident list/detail, pull-reconstruct
│   ├── src/
│   │   ├── api/                         # Typed fetch client for the backend REST API
│   │   ├── auth/                        # API-key context/guard (no JWT — same key as the header)
│   │   ├── components/                  # TimelineView, AIResultPanel
│   │   ├── pages/                       # LoginPage, IncidentListPage, IncidentDetailPage, NewReconstructionPage
│   │   └── *.test.tsx / *.test.ts       # Colocated Vitest + React Testing Library tests
│   ├── Dockerfile                       # Multi-stage: node:20-alpine build -> caddy:2.11.4-alpine runtime
│   └── vite.config.ts                   # Dev-server /api proxy, Vitest config
├── seed/
│   └── seed_events.json                # 32-event POC incident scenario
├── scripts/
│   └── mongo-init.js                   # Loads the seed dataset into MongoDB on container start
├── docs/
│   ├── ITS-Case-Study.md               # Short case study — design decisions, testing, next steps
│   ├── design_document.md              # Architecture, schemas, API contract, build stages
│   ├── api-spec.md                     # Full REST API specification
│   ├── dev_notes.md                    # Locked decisions and parked items
│   ├── mvp-3rdparty-readiness-design.md      # Technical design for the current stage (Seq, Caddy/TLS, SPA, RAG)
│   └── mvp-3rdparty-readiness-sequencing.md  # Coordination/status tracking for the same stage
├── .github/
│   └── workflows/
│       ├── ci.yml                      # dotnet build + test, client build + test, compose config validation
│       ├── caddy-smoke.yml             # Live Caddy/compose smoke test — PRs into main only, path-filtered
│       └── deploy.yml                  # Deploy to the demo EC2 instance on merge to main
├── Caddyfile                           # TLS reverse proxy config — /api/* to the backend, SPA fallback otherwise
├── docker-compose.override.yml.example # Copy to bypass Caddy for local dev (restores direct :5000 access)
├── Dockerfile                          # Backend API image (distinct from client/Dockerfile)
├── IncidentTimeline.slnx               # Solution file — all src/ and tests/ projects
├── CLAUDE.md                           # Claude Code context
├── docker-compose.yml
└── README.md
```

---

## Current stage

The **POC** pipeline — ingestion → normalization → reconstruction → REST API — is
complete, and the **MVP** additions on top of it have landed:

- API key authentication (`X-Api-Key` header, required on every endpoint)
- Incident list/patch/delete endpoints, alongside reconstruct
- `ISanitizationService` — full PII scrubbing (email, phone, IP, secrets/tokens) before
  any data reaches an external service
- `IIncidentAIService` — real Anthropic-backed incident analysis (Claude Sonnet 5),
  never blocking reconstruction if the AI call is unavailable
- `IIncidentContextRetriever` — a curated corpus of similar past incidents, injected
  into the AI prompt

The **3rd-Party Readiness** stage is in progress on top of the MVP
(`docs/mvp-3rdparty-readiness-design.md`):

- ✅ **Seq connector** — a second `IEventSourceConnector` implementation (`connector.type:
  "seq"`), pulling events from Seq's Events API alongside the existing MongoDB connector
- ✅ **React SPA** (`client/`) — login, incident list, incident detail with the AI
  analysis panel, and a pull-reconstruct screen (`POST /incidents/reconstruct/pull`,
  Seq-only). Severity/notes editing and the push-reconstruct form are deferred
- ✅ **Caddy / TLS reverse proxy** — `https://localhost` (or a real domain via
  `SITE_DOMAIN`) by default; `api`/`mongodb` no longer publish ports directly
- ⬜ **RAG pipeline** (Qdrant + Voyage AI) — not started

See `docs/design_document.md` for the full roadmap.

---

## Deployment & CI/CD

Three GitHub Actions workflows automate testing and deployment:

- **`.github/workflows/ci.yml`** — on every push to every branch:
  - `test` — `dotnet build` + `dotnet test`. Excludes tests tagged
    `[Trait("Category", "Integration")]` (e.g. the MongoDB connector's integration
    tests), since those need a live MongoDB instance this job doesn't provision —
    matches the testing rule that unit tests must not depend on a running database.
  - `client-test` — `npm test` (Vitest) + `npm run build` for `client/`.
  - `caddy-validate` — `docker compose config`, cheap and container-free, catching
    Compose/YAML errors in the Caddy setup.
- **`.github/workflows/caddy-smoke.yml`** — on pull requests into `main`, only when
  Caddy/compose-relevant files change: brings the full stack up with `SITE_DOMAIN`
  unset and asserts on Caddy's healthcheck plus a real HTTPS request. Heavier and
  slower than `caddy-validate`, so scoped to PRs rather than every push.
- **`.github/workflows/deploy.yml`** — on merge to `main` (or manually via
  `workflow_dispatch`), SSHes into a running instance and redeploys with
  `git pull && docker compose up -d --build`. Skips doc-only changes (`**.md`,
  `docs/**`) — nothing to redeploy for those.

The instance this currently deploys to is the author's own personal AWS EC2 dev/demo
instance — used for interview/portfolio purposes, not the product's actual deployment
model, which is self-hosted at the customer's own site (see
[Why self-hosted](#why-self-hosted)).

---

## Documentation

| Document | Purpose |
|----------|---------|
| [`docs/ITS-Case-Study.md`](docs/ITS-Case-Study.md) | Short case study — architecture, key design decisions, testing, next improvements |
| [`docs/architecture.md`](docs/architecture.md) | Architecture reference — pipeline, storage model, AI layer design, scaling path |
| [`docs/architecture.html`](docs/architecture.html) | Interactive architecture diagram |
| [`docs/api-spec.md`](docs/api-spec.md) | Full REST API specification with request/response schemas |
| [`docs/design_document.md`](docs/design_document.md) | Consolidated design reference — all decisions, schemas, and build stages |
| [`docs/product_brief.md`](docs/product_brief.md) | Problem, audience, and differentiators |
| [`docs/dev_notes.md`](docs/dev_notes.md) | Locked decisions, parked items, pre-implementation review checklist |
| [`docs/mvp-3rdparty-readiness-design.md`](docs/mvp-3rdparty-readiness-design.md) | Technical design for the current stage — Seq connector, Caddy/TLS, React SPA, RAG |
| [`docs/mvp-3rdparty-readiness-sequencing.md`](docs/mvp-3rdparty-readiness-sequencing.md) | Coordination/status tracking for the same stage |
| [`CLAUDE.md`](CLAUDE.md) | Claude Code context — locked decisions, schema rules, testing rules |

---

## Design partners

If your team manages .NET production environments and investigates incidents manually today, feedback on real incident scenarios is welcome. Open an issue or start a discussion.
