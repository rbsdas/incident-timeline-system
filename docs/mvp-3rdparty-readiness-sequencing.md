# 3rd-Party Readiness — Sequencing & Tracking

> Working note — coordination/status only, same role `mvp-sequencing.md` plays for the
> original MVP features. Full technical design for each item lives in
> `docs/mvp-3rdparty-readiness-design.md`; decisions and reasoning (EC2 audit, TLS/domain
> analysis, pull-connector contract check) live in `dev_notes.md` Parked Item 4. This doc
> tracks what's done, what's next, and what depends on what — nothing else.

**Goal:** make the MVP usable by a real third party. Not a standalone batch of feature
requests — these four items are the concrete means to that goal, plus TLS as the hardening
that makes any of them safe to expose to a real network. See `dev_notes.md` Stage Summary
for how this stage ("3rd-Party Readiness") fits alongside POC/MVP/Post-MVP/Scaling Phase 1.

**Scope note:** RAG rides along in this sprint but isn't itself required for 3rd-party
readiness — Seq, TLS, and the UI are. Included because the work is landing in the same
pass, not because it's a blocker for the others.

**v1 scope, per mentor direction (2026-08-21):** ship a working version of each item,
defer the rest rather than gold-plating before the first release — build, ship, get
feedback, iterate. Every item below has real scope cut to a v1; nothing is silently
dropped — see `docs/mvp-3rdparty-readiness-design.md`'s **"For Later"** section for the
full, per-item list of what's deferred (and, for the RAG bootstrap seed specifically,
why it's questioned rather than just postponed).

## Items

| Item | Depends on | Parallel group | Est. time (v1, trimmed) | Status |
|---|---|---|---|---|
| Seq connector | none | 1 | ~0.7–0.8d | Done — implemented, 21 unit tests passing, manual smoke test against a real `datalust/seq` instance passed 2026-08-24 |
| React SPA | none — builds `client/` from scratch; targets `localhost:5000` in dev via a Vite dev-server proxy (`client/vite.config.ts`), no backend CORS change | 2 | ~2d | Done — implemented, 28 Vitest tests passing, `npm run build` verified. LoginPage, IncidentListPage, IncidentDetailPage only (read-only v1); PATCH/reconstruct UI deferred per "For Later." **Updated 2026-08-26:** a pull-reconstruct screen (`POST /incidents/reconstruct/pull`) shipped, no longer deferred — PATCH editing and the push-reconstruct form remain deferred. |
| Caddy / TLS | React SPA (§3) — targets the real `client/` app built there; **decided 2026-08-24 to sequence after the SPA instead of before it**, so no placeholder `client/` scaffold is needed | 3 | ~1–1.5d | Done — merged via PR #33: Caddy reverse proxy (`Caddyfile`, `caddy` service in `docker-compose.yml`), `SITE_DOMAIN`-unset fallback fix with healthcheck + CI smoke test, `docker-compose.override.yml.example` for direct `:5000` access during dev |
| RAG (Qdrant + Voyage AI) | Caddy/TLS (§2) — decided 2026-08-25 to sequence after it rather than run in parallel, specifically to avoid both items editing `docker-compose.yml`/`.env`/README's env-var lists at the same time | 4 | ~3–3.3d | Not started |

Estimates anchored against this project's own historical day-estimates
(`design_document.md` §11) for comparable-complexity work, not a generic figure — treat as
directional, add the ~20–25% buffer this project's own estimate tables already use
elsewhere, and expect Seq/Caddy in particular to move once there's real contact with
Seq's actual API and real DNS/cert behavior.

**Sequencing:** Group 1 (Seq connector) first, per explicit request — fully independent of
the other three. Group 2 (React SPA) next — builds `client/` from scratch, developed and
tested against `localhost:5000` directly via `client/vite.config.ts`'s dev-server proxy; no
dependency on Caddy/TLS. Group 3 (Caddy/TLS) next — targets the now-real `client/` app from
Group 2 (no placeholder scaffold needed, per the 2026-08-24 reordering decision). Group 4
(RAG) last, after Caddy/TLS lands — **decided 2026-08-25: no longer parallel with Caddy/TLS**,
specifically so RAG's own `docker-compose.yml`/env-var/README changes never race Caddy/TLS's.
RAG has no other dependency — disjoint files from everything else.

**Superseded once Caddy/TLS merged (PR #33):** the paragraph below describes the state
before that merge. `docker-compose.yml` now has a `caddy` service that serves the built
`client/`, so the SPA is part of the default deployment.

**Confirmed 2026-08-24: merging React SPA to `main` does not put it live on the EC2 demo.**
`docker-compose.yml` has no service that builds or serves `client/` until Caddy/TLS adds one
— the EC2 auto-deploy pipeline (`.github/workflows/deploy.yml`'s `git pull && docker compose
up -d --build`) runs against the same compose file it always has, so the merged `client/`
directory sits unreferenced in the repo until Caddy/TLS lands. React SPA development and
testing happen entirely locally against `localhost:5000` (via the Vite proxy, or an SSH
tunnel to the EC2 API per `dev_notes.md` Parked Item 4's existing cross-machine-demo
guidance) — nothing user-facing changes on the live demo box until the Caddy/TLS item ships.

**Known tradeoff, recorded deliberately:** choosing Seq deviates from Parked Item 6's Tier
ranking (see `dev_notes.md` Parked Item 6). Note on Parked Item 9: this item's v1 scope
ships with no automated integration-test suite at all (unit tests + one manual smoke test
only — see "For Later" below), so Parked Item 9's ad hoc-pattern trigger does not fire here.

**Docs to update as each item ships** (Documentation Scope Rule — see `docs/mvp-3rdparty-readiness-design.md`
for the per-item list): `dev_notes.md`, `design_document.md`, `api-spec.md`, `CLAUDE.md`
(its "Do Not Implement Early" list names both the React dashboard and Qdrant/RAG/vector
embeddings — both are being deliberately pulled forward here), `README.md`.
