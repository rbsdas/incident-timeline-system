# Incident Timeline System (ITS): Case Study

**A .NET 10 back-end service that merges application logs and deployment events into one ordered, auditable incident timeline, served over a REST API.**

When something breaks in production, the evidence is spread across log stores and deployment tooling, each with its own format and clock. ITS ingests those signals, normalizes them to one schema in UTC, removes duplicates, and rebuilds a chronological timeline for any time window and set of services. The reconstruction is rule-based and deterministic. An optional AI layer can suggest root causes on top of it, but it never changes the timeline itself.

The repository is private. Everything below is taken from the code, tests and config in it.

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

**Main components** (one C# project each, each with its own xUnit test project):

- **Api**: ASP.NET Core controllers, API key authentication on the `X-Api-Key` header, and a global exception handler. A fallback authorization policy means every endpoint needs the key, and the app refuses to start if no key is configured.
- **Ingestion**: validates and maps incoming batches, calls normalization, and bulk-inserts into MongoDB.
- **Normalization**: converts timestamps to UTC and lowercases source and type.
- **Connectors**: an `IEventSourceConnector` interface with two separate implementations, picked by a type key at request time. The Seq connector is the real integration: it pulls from Seq's events API over HTTP and maps Seq levels and properties to the ITS schema. The MongoDB connector reads a separate source collection and exists to prove the abstraction, not as a production integration. Pulled events from either are written through the same ingestion path as pushed events.
- **Reconstruction**: window queries, incident create or update, and the AI signal-quality gate.
- **Sanitization**: PII and credential scrubbing, the Anthropic-backed AI service, and a reference-context retriever.
- **client/**: a React 18 + TypeScript + Vite SPA with login, incident list, incident detail and a pull-reconstruct form.

**Stack:** C# / .NET 10, ASP.NET Core, MongoDB 7.0 (MongoDB.Driver 3.9), Docker Compose (MongoDB, Seq, API, Caddy), Caddy as TLS reverse proxy and static host for the SPA, GitHub Actions for CI and for deploying to an AWS EC2 instance over SSH.

## Key design decisions

**1. Deduplication is enforced by the database, not application code.**
A unique compound index on `{ timestamp, source, service, message }` is created at startup (`MongoDbIndexInitializer.cs`). Ingestion does an unordered `InsertMany` and counts duplicate-key errors (code 11000) as `duplicatesDropped` (`MongoEventRepository.cs`). *Why:* the database enforces uniqueness atomically, so a retried batch or a repeated pull of the same window is idempotent and cannot create duplicates, even under concurrent requests. Dedup lives only in ingestion, which keeps the other stages simple.

**2. Normalization is stateless.**
`NormalizationService` has no dependencies and no I/O. It converts timestamps to UTC, lowercases `source` and `type`, and stamps `normalizedAt` (`NormalizationService.cs`). *Why:* a pure transform is trivial to test (9 focused tests) and to reason about, and it can be reused by every ingestion path. Related to this, events are immutable once stored and never tagged with an incident ID. An incident stores only its window and service filter, and the timeline is re-queried from the events collection on every read (`ReconstructionService.BuildResponseAsync`). Changing an incident's window can therefore never leave a stale stored timeline behind.

**3. Sanitization runs before anything can reach the LLM, and the type system enforces it.**
`ISanitizationService` takes a `ReconstructedTimeline` and returns a `SanitizedTimeline`. The AI service only accepts `SanitizedTimeline`, so an unsanitized timeline cannot be passed to it by mistake. `SanitizationService.cs` uses compiled regexes to redact emails, phone numbers, IPv4 addresses and credentials (Bearer tokens, `key=value` secrets, AWS access key IDs, Stripe-style `sk_live_`/`sk_test_` keys, GitHub tokens). It logs what it stripped without logging the values.

**4. Two separate AI guardrails, one before the call and one after.**

- **Guardrail 1: pre-call signal-quality gate** (`ReconstructionService.EvaluateConfidentModeGate`, thresholds in `ConfidentModeGateSettings` and `appsettings.json`). The timeline must have at least 1 deployment event, at least 15 events, at least 2 distinct sources, and an event span of at most 30 minutes. If any check fails, the LLM is **never called**. The service builds a "humble" result in .NET that lists every failed condition and points to the earliest anomaly-flagged event (or the earliest error). Context retrieval is skipped too. Tests cover each threshold on its own, all failing together, and config-driven thresholds.
- **Guardrail 2: post-call grounding check** (`AnthropicIncidentAIService.AnalyzeAsync`). The model must return JSON that matches a strict schema. Each root-cause hypothesis has to cite a `triggerEvent.eventId`. The service collects the event IDs that were actually sent in the prompt. If any hypothesis cites an ID outside that set, the whole response is rejected and marked `Unavailable` with the reason "AI response referenced an event not present in the source timeline." Covered by `AnalyzeAsync_ResponseReferencesUnknownEventId_ReturnsUnavailableMode`.

The AI service never throws. Timeouts, API errors and malformed JSON become an `Unavailable` result with a short, curated reason. Raw exception text stays in server logs. If the AI fails, reconstruction still succeeds.

## Testing

| Suite | Tests | Result |
|---|---|---|
| Backend unit tests (xUnit + Moq, 6 projects) | 263 | all pass |
| Frontend (Vitest + React Testing Library, 9 files) | 44 | all pass |
| Backend integration tests (real MongoDB, MongoDB connector) | 7 | need Docker; not run in CI |

Backend breakdown: Reconstruction 75, Sanitization 73, Api 54, Connectors 33, Ingestion 19, Normalization 9. Unit tests never touch a database or the network. Repositories and the Anthropic client are mocked behind interfaces. The SDK client has no mockable surface, so I wrapped it in a small `IAnthropicMessagesClient` interface. Coverage includes chronological ordering and service interleaving, window filtering, incident create vs. update, reads after a window change returning events for the new window, duplicate counting, the optional `anomaly` field, each gate threshold, the grounding check, SDK failure mapping, auth handler behavior and controller status codes.

**CI (GitHub Actions, `ci.yml`, every push):** restore, Release build and `dotnet test` excluding the `Integration` category. In parallel: `npm ci`, Vitest and a production build of the SPA, plus a `docker compose config` validation. A separate workflow brings up the full Compose stack and smoke-tests HTTPS through Caddy on pull requests that touch the proxy or Compose files.

## What I would improve next

1. **Card-number redaction.** The sanitizer has no pattern for primary account numbers. For payments data, I would add a PAN detector with a Luhn check before any further AI use.
2. **Gate deployment on CI, and run integration tests in CI.** The deploy workflow triggers on pushes to `main` independently of the CI workflow, so a failing build is not blocked from deploying. The real-MongoDB integration tests, and an integration test of the dedup index itself (today dedup is only tested through a mocked repository), should run in CI against a MongoDB service container.
3. **Error handling and concurrency on writes.** `BulkInsertAsync` counts only duplicate-key errors, so any other per-document write error drops the event silently without reporting it. Separately, incident updates are a read-modify-write full-document replace with no version check, so a concurrent PATCH and reconstruct on the same incident can lose a write. This is documented in the code as an accepted single-user limitation. I would surface non-duplicate write errors and add an optimistic-concurrency version field.
