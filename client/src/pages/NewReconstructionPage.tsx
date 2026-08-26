import { useRef, useState, type FormEvent } from "react";
import { Link, useNavigate } from "react-router-dom";
import { ApiError, apiFetch } from "../api/client";
import type { PullReconstructRequest, ReconstructResponse } from "../api/types";

// datetime-local values have no timezone designator, so the Date constructor
// parses them as local time — exactly what the input represents. Converting
// to ISO gives the UTC string the API expects.
function toIsoUtc(localValue: string): string {
  return new Date(localValue).toISOString();
}

function parseServices(input: string): string[] {
  return input
    .split(",")
    .map((s) => s.trim())
    .filter((s) => s.length > 0);
}

const SUBMIT_LABEL = "Pull & reconstruct";
const SUBMIT_LABEL_INITIAL = "Pulling & reconstructing...";
// This is one blocking call — pull, ingest, sanitize, and (if the dual-mode
// gate passes) a real Anthropic round-trip — with no server-side staging
// signal. This is a client-side guess at "probably talking to the AI by
// now," not a real progress update, purely so a multi-second wait doesn't
// read as stuck.
const SUBMIT_LABEL_STAGE_TWO_DELAY_MS = 3000;
const SUBMIT_LABEL_STAGE_TWO = "Still working — contacting AI service...";

export function NewReconstructionPage() {
  const navigate = useNavigate();
  const [incidentId, setIncidentId] = useState("");
  const [windowStart, setWindowStart] = useState("");
  const [windowEnd, setWindowEnd] = useState("");
  const [services, setServices] = useState("");
  const [discoveredBy, setDiscoveredBy] = useState("");
  const [severity, setSeverity] = useState("");
  const [notes, setNotes] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [submitLabel, setSubmitLabel] = useState(SUBMIT_LABEL_INITIAL);
  const stageTimer = useRef<ReturnType<typeof setTimeout> | null>(null);

  async function handleSubmit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setSubmitting(true);
    setSubmitLabel(SUBMIT_LABEL_INITIAL);
    stageTimer.current = setTimeout(() => setSubmitLabel(SUBMIT_LABEL_STAGE_TWO), SUBMIT_LABEL_STAGE_TWO_DELAY_MS);

    const trimmedIncidentId = incidentId.trim();
    const request: PullReconstructRequest = {
      window: { start: toIsoUtc(windowStart), end: toIsoUtc(windowEnd) },
      connector: { type: "seq" },
    };
    if (trimmedIncidentId.length > 0) request.incidentId = trimmedIncidentId;
    const trimmedServices = parseServices(services);
    if (trimmedServices.length > 0) request.services = trimmedServices;
    const trimmedDiscoveredBy = discoveredBy.trim();
    if (trimmedDiscoveredBy.length > 0) request.discoveredBy = trimmedDiscoveredBy;
    if (severity.length > 0) request.severity = severity;
    const trimmedNotes = notes.trim();
    if (trimmedNotes.length > 0) request.notes = trimmedNotes;

    try {
      const response = await apiFetch<ReconstructResponse>("/incidents/reconstruct/pull", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(request),
      });
      navigate(`/incidents/${response.incidentId}`);
    } catch (err) {
      if (err instanceof ApiError && err.status === 404) {
        setError(`No incident found with ID "${trimmedIncidentId}". Leave the field blank to create a new one.`);
      } else {
        const message = err instanceof Error ? err.message : "Failed to pull and reconstruct.";
        setError(message);
      }
    } finally {
      if (stageTimer.current !== null) clearTimeout(stageTimer.current);
      setSubmitting(false);
    }
  }

  return (
    <main>
      <Link className="back-link" to="/incidents">
        ← Back to incidents
      </Link>
      <h1 style={{ fontSize: "1.6rem" }}>New reconstruction</h1>

      <div className="card" style={{ maxWidth: "620px" }}>
        <p className="section-label">Pull events &amp; reconstruct</p>
        <form onSubmit={handleSubmit}>
          {error && <div className="error-banner">{error}</div>}

          <div className="field">
            <label htmlFor="incidentId">Incident ID</label>
            <input
              id="incidentId"
              type="text"
              placeholder="Existing incident's ID"
              value={incidentId}
              onChange={(event) => setIncidentId(event.target.value)}
            />
            <p className="field-help">Leave blank to create a new incident. Enter an existing ID to update its window.</p>
          </div>

          <div className="field">
            <label htmlFor="connectorType">Source</label>
            <select id="connectorType" value="seq" disabled>
              <option value="seq">Seq</option>
            </select>
          </div>

          <div className="field-row">
            <div className="field">
              <label htmlFor="windowStart">Window start</label>
              <input
                id="windowStart"
                type="datetime-local"
                value={windowStart}
                onChange={(event) => setWindowStart(event.target.value)}
                required
              />
            </div>
            <div className="field">
              <label htmlFor="windowEnd">Window end</label>
              <input
                id="windowEnd"
                type="datetime-local"
                value={windowEnd}
                onChange={(event) => setWindowEnd(event.target.value)}
                required
              />
            </div>
          </div>

          <div className="field">
            <label htmlFor="services">Services</label>
            <input
              id="services"
              type="text"
              placeholder="e.g. payment-api, order-processor"
              value={services}
              onChange={(event) => setServices(event.target.value)}
            />
            <p className="field-help">Leave blank to pull all services in the window.</p>
          </div>

          <div className="field">
            <label htmlFor="discoveredBy">Discovered by</label>
            <input
              id="discoveredBy"
              type="text"
              placeholder="e.g. dan@company.com"
              value={discoveredBy}
              onChange={(event) => setDiscoveredBy(event.target.value)}
            />
          </div>

          <div className="field">
            <label htmlFor="severity">Severity</label>
            <select id="severity" value={severity} onChange={(event) => setSeverity(event.target.value)}>
              <option value="">— None —</option>
              <option value="low">Low</option>
              <option value="medium">Medium</option>
              <option value="high">High</option>
              <option value="critical">Critical</option>
            </select>
          </div>

          <div className="field">
            <label htmlFor="notes">Notes</label>
            <textarea
              id="notes"
              placeholder="Free text — anything worth recording about this incident."
              value={notes}
              onChange={(event) => setNotes(event.target.value)}
            />
          </div>

          <div className="btn-row">
            <button
              className="btn-primary"
              type="submit"
              disabled={submitting || windowStart.length === 0 || windowEnd.length === 0}
            >
              {submitting && <span className="spinner" aria-hidden="true" />}
              {submitting ? submitLabel : SUBMIT_LABEL}
            </button>
            <Link className="btn-link" to="/incidents">
              Cancel
            </Link>
          </div>
        </form>
      </div>
    </main>
  );
}
