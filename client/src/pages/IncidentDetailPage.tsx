import { useCallback, useEffect, useState } from "react";
import { Link, useParams } from "react-router-dom";
import { ApiError, apiFetch } from "../api/client";
import type { ReconstructResponse } from "../api/types";
import { TimelineView } from "../components/TimelineView";
import { AIResultPanel } from "../components/AIResultPanel";

type LoadState =
  | { status: "loading" }
  | { status: "not-found" }
  | { status: "error"; message: string }
  | { status: "ready"; incident: ReconstructResponse };

export function IncidentDetailPage() {
  const { incidentId } = useParams<{ incidentId: string }>();
  const [state, setState] = useState<LoadState>({ status: "loading" });

  const load = useCallback(() => {
    if (!incidentId) return;
    setState({ status: "loading" });
    apiFetch<ReconstructResponse>(`/incidents/${encodeURIComponent(incidentId)}`)
      .then((incident) => setState({ status: "ready", incident }))
      .catch((err: unknown) => {
        if (err instanceof ApiError && err.status === 404) {
          setState({ status: "not-found" });
          return;
        }
        const message = err instanceof Error ? err.message : "Failed to load incident.";
        setState({ status: "error", message });
      });
  }, [incidentId]);

  useEffect(() => {
    load();
  }, [load]);

  return (
    <main>
      <Link className="back-link" to="/incidents">
        ← Back to incidents
      </Link>

      {state.status === "loading" && <p className="loading-state">Loading incident...</p>}

      {state.status === "not-found" && <p className="empty-state">Incident not found.</p>}

      {state.status === "error" && (
        <div className="error-banner">
          {state.message}{" "}
          <button className="btn-primary" onClick={load} style={{ marginLeft: "0.6rem" }}>
            Retry
          </button>
        </div>
      )}

      {state.status === "ready" && (
        <>
          <h1 style={{ fontSize: "1.4rem", marginBottom: "0.2rem" }}>{state.incident.incidentId}</h1>
          <p className="empty-state" style={{ textAlign: "left", padding: 0, marginTop: 0 }}>
            {new Date(state.incident.window.start).toISOString()} – {new Date(state.incident.window.end).toISOString()}
            {" · "}
            {state.incident.services.join(", ") || "all services"}
          </p>

          <div style={{ display: "flex", flexDirection: "column", gap: "1.5rem", marginTop: "1.5rem" }}>
            <section className="card">
              <h2 style={{ fontSize: "1.05rem", marginTop: 0 }}>Timeline</h2>
              <TimelineView events={state.incident.timeline} />
            </section>

            <AIResultPanel ai={state.incident.ai} />
          </div>
        </>
      )}
    </main>
  );
}
