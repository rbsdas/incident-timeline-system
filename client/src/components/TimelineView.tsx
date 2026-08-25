import type { TimelineEventDto } from "../api/types";

function formatTimestamp(timestamp: string): string {
  return new Date(timestamp).toISOString().replace("T", " ").replace("Z", " UTC");
}

export function TimelineView({ events }: { events: TimelineEventDto[] }) {
  if (events.length === 0) {
    return <p className="empty-state">No events in this window.</p>;
  }

  return (
    <ol className="timeline">
      {events.map((event, index) => (
        // Events have no stable id in this lean shape (see EventDetailDto vs.
        // TimelineEventDto) — timestamp+service+type+index is stable within a
        // single render of an already-ordered, immutable list.
        <li key={`${event.timestamp}-${event.service}-${event.type}-${index}`}>
          <div className="ts">{formatTimestamp(event.timestamp)}</div>
          <div className="msg">
            {/* anomaly is bool | null: null means "never evaluated," not
                "confirmed not anomalous" — only a true flag gets a badge. */}
            {event.anomaly === true && <span className="pill pill--anomaly">Anomaly</span>}{" "}
            <span className="pill">{event.service}</span> <span className="pill">{event.type}</span> {event.message}
          </div>
        </li>
      ))}
    </ol>
  );
}
