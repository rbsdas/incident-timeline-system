# Incident Timeline System — Product Brief

> What this system is, who it is for, and why it is built the way it is.

---

## The problem

During a production incident, DevOps engineers and developers waste significant time manually stitching together logs from disparate systems to understand what happened and in what order. A typical investigation involves switching between a log aggregator, a deployment dashboard, a queue monitoring tool, and sometimes raw log files — each in its own format, its own timezone, its own definition of what an "event" looks like.

The result is a slow, error-prone, high-pressure archaeology exercise at exactly the moment when speed matters most.

This is not a tooling gap unique to a few teams. It is the default experience for small-to-mid engineering teams that have not invested in a full observability stack — and that describes the majority of .NET production environments today.

---

## What this system does

A .NET backend service that ingests logs, deployment signals, and queue events from multiple sources, normalizes and sorts them chronologically, and exposes the result via REST API as a clear incident story.

A DevOps engineer submits a time window and receives back a single ordered timeline showing exactly what happened across all services and sources — with an AI-generated narrative summary and ranked root cause hypotheses on top.

The core metric is **Time to Root Cause (TTRC)**. Everything in the design is oriented around reducing it.

---

## Who it is for

Small-to-mid .NET engineering teams managing production environments without a mature observability stack. Specifically:

- Teams that rely on Azure Service Bus, RabbitMQ, or NServiceBus as primary queue infrastructure
- Teams where incident investigation today means manually correlating logs across multiple tools
- Teams that cannot justify the cost and complexity of full APM platforms like Datadog or New Relic, but still need auditable incident records

This is an intentionally narrow target. The system does not try to replace full observability platforms. It solves one problem — incident story reconstruction — for one ecosystem — .NET — and does it well.

---

## What makes it different

**Narrow focus.** Most observability tools collect everything and let you figure out the story yourself. This system produces the story directly — a chronological, auditable sequence of what happened and why.

**Honest AI.** The AI layer operates in two explicit runtime modes. When signal quality is high, it produces a root cause hypothesis with explicit reasoning. When signals are sparse or ambiguous, it says so — it surfaces the most anomalous event and states what is missing, rather than guessing. A system that always produces an answer regardless of signal quality creates false confidence at exactly the moment an engineer needs to trust their tools.

**Auditable boundary.** The deterministic reconstruction pipeline and the AI presentation layer are architecturally separated. The reconstructed timeline is always reliable evidence — it can be used in a post-incident review regardless of what the AI layer produces. AI-generated conclusions are clearly marked as such in the API response, and consumers can choose to ignore them entirely.

**Designed to get smarter.** As the system accumulates incident history, the AI layer evolves from reactive summarization toward proactive pattern recognition. RAG over historical incidents improves root cause hypothesis ranking over time — the system learns from every incident stored.

---

## How it is built

| Layer | Technology |
|-------|------------|
| Backend API | ASP.NET Core (C# / .NET) |
| Operational storage | MongoDB Community (Docker) |
| Vector storage | Qdrant (Docker) + Voyage AI embeddings — planned, not yet built |
| AI provider | Anthropic SDK, behind `IIncidentAIService` interface |
| Frontend | React SPA — read-only v1 shipped (incident list/detail, Seq pull-reconstruct screen) |
| Deployment | Docker / docker-compose, self-hosted first, Caddy reverse proxy with TLS |
| Auth | API key at MVP, JWT upgrade path when multi-user needed |

The AI provider is hidden behind a single interface — swapping Anthropic for OpenAI or Azure OpenAI is a one-class change with no architectural impact.

---

## Build stages

**POC (2 weeks)** — proves the core pipeline end-to-end. Ingest logs and deployment signals, normalize, reconstruct, return a chronological timeline via REST API. No AI, no frontend, no auth. Success criterion: a developer can POST a batch of mixed events and receive back a clean ordered timeline JSON.

**MVP (2 weeks)** — adds queue depth as a third source, the full AI summarization layer with dual-mode behaviour, PII sanitization (`ISanitizationService`), and API key authentication. Success criterion: a DevOps engineer gets a single API call that returns a structured incident story with an AI narrative and clear deterministic/AI field separation.

**3rd-Party Readiness** — makes the MVP usable by a real third party: a Seq pull connector, a read-only React SPA (pulled forward from Scaling Phase 1), and a Caddy reverse proxy terminating TLS in front of the API and SPA. RAG over historical incidents (Qdrant + Voyage AI) is sequenced last in this stage and has not started.

**Scaling Phase 1 (2 weeks)** — adds rule-based anomaly detection and extends the React SPA beyond its read-only v1 (severity/notes editing, push-reconstruct form). If RAG has not shipped by then, the Qdrant vector store and embedding pipeline land here. Once RAG is in, the system improves with every incident stored.

**Scaling Phase 2+** — Python microservice extraction for RAG and embedding logic, fine-tuned model option, Azure deployment support.

---

## Current status

POC and MVP are complete. The 3rd-Party Readiness stage has shipped the Seq connector, the read-only React SPA and Caddy/TLS. RAG (Qdrant + Voyage AI) has not started.

Design partners sought — if your team manages .NET production environments and investigates incidents manually today, contact details below.

---

## Contact

<!-- Add contact details or GitHub Discussions link here when ready -->
