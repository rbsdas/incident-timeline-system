import { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { apiFetch } from "../api/client";
import type { IncidentSummaryDto } from "../api/types";

type LoadState =
  | { status: "loading" }
  | { status: "error"; message: string }
  | { status: "ready"; incidents: IncidentSummaryDto[] };

export function IncidentListPage() {
  const [state, setState] = useState<LoadState>({ status: "loading" });
  const [reloadKey, setReloadKey] = useState(0);

  // `cancelled` guards against two races: a fetch resolving after the
  // component unmounts, and a stale fetch resolving after a newer one
  // (e.g. Retry clicked twice in quick succession) has already landed.
  useEffect(() => {
    let cancelled = false;
    setState({ status: "loading" });
    apiFetch<IncidentSummaryDto[]>("/incidents")
      .then((incidents) => {
        if (!cancelled) setState({ status: "ready", incidents });
      })
      .catch((err: unknown) => {
        if (cancelled) return;
        const message = err instanceof Error ? err.message : "Failed to load incidents.";
        setState({ status: "error", message });
      });
    return () => {
      cancelled = true;
    };
  }, [reloadKey]);

  return (
    <main>
      <div style={{ display: "flex", alignItems: "center", justifyContent: "space-between" }}>
        <h1 style={{ fontSize: "1.6rem" }}>Incidents</h1>
        <Link className="btn-primary" to="/incidents/new">
          New Reconstruction
        </Link>
      </div>

      {state.status === "loading" && <p className="loading-state">Loading incidents...</p>}

      {state.status === "error" && (
        <div className="error-banner">
          {state.message}{" "}
          <button
            className="btn-primary"
            onClick={() => setReloadKey((key) => key + 1)}
            style={{ marginLeft: "0.6rem" }}
          >
            Retry
          </button>
        </div>
      )}

      {state.status === "ready" && state.incidents.length === 0 && (
        <p className="empty-state">No incidents yet.</p>
      )}

      {state.status === "ready" && state.incidents.length > 0 && (
        <table className="incident-list">
          <thead>
            <tr>
              <th>Incident</th>
              <th>Window</th>
              <th>Services</th>
              <th>Events</th>
              <th>Severity</th>
              <th>AI</th>
              <th>Updated</th>
            </tr>
          </thead>
          <tbody>
            {state.incidents.map((incident) => (
              <tr key={incident.incidentId}>
                <td>
                  <Link to={`/incidents/${incident.incidentId}`}>{incident.incidentId}</Link>
                </td>
                <td>
                  {new Date(incident.window.start).toISOString().slice(0, 16).replace("T", " ")} –{" "}
                  {new Date(incident.window.end).toISOString().slice(0, 16).replace("T", " ")}
                </td>
                <td>{incident.services.join(", ") || "all"}</td>
                <td>
                  {incident.eventCount} ({incident.anomalyCount} anomalous)
                </td>
                <td>
                  {incident.severity && (
                    <span className={`pill pill--severity-${incident.severity.toLowerCase()}`}>{incident.severity}</span>
                  )}
                </td>
                <td>{incident.aiMode && <span className="pill">{incident.aiMode}</span>}</td>
                <td>{new Date(incident.updatedAt).toISOString().slice(0, 16).replace("T", " ")}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </main>
  );
}
