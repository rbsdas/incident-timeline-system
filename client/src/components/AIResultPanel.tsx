import type { AIResult, ReferenceIncident } from "../api/types";

function ReferenceIncidentsList({ items }: { items: ReferenceIncident[] }) {
  return (
    <div>
      <div className="ai-label">Similar past incidents</div>
      <ul>
        {items.map((item) => (
          <li key={item.incidentId}>
            <strong>{item.incidentId}</strong>
            {typeof item.similarity === "number" && ` (${Math.round(item.similarity * 100)}% similar)`} — {item.summary}
          </li>
        ))}
      </ul>
    </div>
  );
}

// Rendered in its own labeled container, separate from TimelineView's
// deterministic event list — the architectural separation design_document.md
// §11 Feature 18 names explicitly ("deterministic/AI separation"), not just
// an incidental consequence of these being different components.
export function AIResultPanel({ ai }: { ai: AIResult | null }) {
  if (ai === null) {
    return (
      <section className="ai-panel" aria-label="AI-generated analysis">
        <span className="ai-label">AI analysis</span>
        <p className="empty-state">AI analysis was never run for this incident.</p>
      </section>
    );
  }

  if (ai.mode === "confident") {
    return (
      <section className="ai-panel" aria-label="AI-generated analysis">
        <span className="ai-label">AI analysis — confident</span>
        <p>{ai.summary}</p>
        {ai.rootCauseHypotheses && ai.rootCauseHypotheses.length > 0 && (
          <ol>
            {ai.rootCauseHypotheses.map((h) => (
              <li key={h.rank}>
                <strong>{h.confidence} confidence:</strong> {h.description}
              </li>
            ))}
          </ol>
        )}
        {ai.truncatedEventCount != null && (
          <p className="empty-state">Analysis truncated {ai.truncatedEventCount} events over the configured cap.</p>
        )}
        {ai.referenceIncidents && ai.referenceIncidents.length > 0 && (
          <ReferenceIncidentsList items={ai.referenceIncidents} />
        )}
      </section>
    );
  }

  if (ai.mode === "humble") {
    return (
      <section className="ai-panel" aria-label="AI-generated analysis">
        <span className="ai-label">AI analysis — humble</span>
        <p>{ai.reason}</p>
        {ai.missingSignal && <p className="empty-state">{ai.missingSignal}</p>}
        {ai.mostAnomalousEvent && (
          <p>
            Most anomalous event: <span className="pill">{ai.mostAnomalousEvent.service}</span>{" "}
            <span className="pill">{ai.mostAnomalousEvent.type}</span> at{" "}
            {new Date(ai.mostAnomalousEvent.timestamp).toISOString()}
          </p>
        )}
      </section>
    );
  }

  // unavailable
  return (
    <section className="ai-panel" aria-label="AI-generated analysis">
      <span className="ai-label">AI analysis — unavailable</span>
      <p className="error-banner">{ai.reason}</p>
      {ai.referenceIncidents && ai.referenceIncidents.length > 0 && (
        <ReferenceIncidentsList items={ai.referenceIncidents} />
      )}
    </section>
  );
}
