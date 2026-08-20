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

## Items

| Item | Depends on | Parallel group | Est. time | Status |
|---|---|---|---|---|
| Seq connector | none | 1 | TBD | Not started |
| Caddy / TLS | none — includes its own placeholder `client/` scaffold, so it builds and is verifiable standalone without waiting on the React SPA | 2 | TBD | Not started |
| React SPA | Caddy/TLS for the production same-origin path (no CORS code needed); can be developed standalone against `localhost:5000` in the meantime | 3 | TBD | Not started |
| RAG (Qdrant + Voyage AI) | none | 3 | TBD | Not started |

**Sequencing:** Group 1 (Seq connector) first, per explicit request — fully independent of
the other three. Group 2 (Caddy/TLS) next — a shared dependency for what follows (Caddy's
same-origin proxy removes the need for CORS code). Group 3 (React SPA, RAG) run in
parallel after that — disjoint files, no shared dependency between them.

**Known tradeoff, recorded deliberately, not an oversight:** choosing the Seq connector now
instead of the File/directory connector means File stays unbuilt, and `dev_notes.md`
Parked Item 9's ad hoc integration-test pattern (no shared `IncidentTimeline.IntegrationTests`
harness) gets repeated a second time rather than triggering that harness's build. See
`dev_notes.md` Parked Item 6 for the full connector-landscape reasoning this deviates from.

**Docs to update as each item ships** (Documentation Scope Rule — see `docs/mvp-3rdparty-readiness-design.md`
for the per-item list): `dev_notes.md`, `design_document.md`, `api-spec.md`, `CLAUDE.md`
(its "Do Not Implement Early" list names both the React dashboard and Qdrant/RAG/vector
embeddings — both are being deliberately pulled forward here), `README.md`.
