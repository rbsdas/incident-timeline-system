# Incident Timeline System

A .NET backend service that reconstructs a clear, chronological incident story from logs, deployment signals, and queue events — replacing the manual multi-system log-hunting that DevOps engineers do today during production incidents.

Submit a time window, get back a single ordered timeline. No more switching between tools mid-incident.

---

## Requirements

- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (or Docker Engine + docker-compose)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) — only needed if running outside Docker

---

## Run

```bash
docker-compose up
```

The API will be available at `http://localhost:5000`.  
MongoDB runs on port `27017` (internal to the compose network).

To stop:

```bash
docker-compose down
```

---

## Load the seed dataset

The seed dataset contains 32 realistic events across two services (`payment-api`, `order-processor`) representing a deployment-triggered incident: deploy at 14:03 → queue spike → cascading errors → downstream SLA breaches → recovery by 14:15.

**Push** — wrap the seed array in the required request envelope:

```bash
curl -X POST http://localhost:5000/events/ingest \
  -H "Content-Type: application/json" \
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
│   ├── IncidentTimeline.Api/           # ASP.NET Core entry point
│   ├── IncidentTimeline.Ingestion/     # Ingestion endpoint, deduplication, DTOs
│   ├── IncidentTimeline.Normalization/ # UTC normalization, source/type tagging
│   └── IncidentTimeline.Reconstruction/# Timeline assembly, incident records
├── tests/
│   ├── IncidentTimeline.Ingestion.Tests/
│   ├── IncidentTimeline.Normalization.Tests/
│   └── IncidentTimeline.Reconstruction.Tests/
├── seed/
│   └── seed_events.json                # 32-event POC incident scenario
├── docs/
│   ├── design_document.md              # Architecture, schemas, API contract, build stages
│   ├── api-spec.md                     # Full REST API specification
│   └── dev_notes.md                    # Locked decisions and parked items
├── CLAUDE.md                           # Claude Code context
├── docker-compose.yml
└── README.md
```

---

## Current stage

**POC** — the ingestion → normalization → reconstruction → REST API pipeline.  
No AI, no frontend, no auth at this stage. See `docs/design_document.md` for the full roadmap.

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
