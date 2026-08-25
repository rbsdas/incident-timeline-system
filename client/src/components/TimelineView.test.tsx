import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { TimelineView } from "./TimelineView";
import type { TimelineEventDto } from "../api/types";

function event(overrides: Partial<TimelineEventDto>): TimelineEventDto {
  return {
    timestamp: "2024-03-15T14:00:00Z",
    source: "logs",
    service: "payment-api",
    type: "info",
    message: "default message",
    anomaly: null,
    ...overrides,
  };
}

describe("TimelineView", () => {
  it("renders events in the order given (chronological order is the caller's responsibility, the server's)", () => {
    const events = [
      event({ timestamp: "2024-03-15T14:00:05Z", message: "first" }),
      event({ timestamp: "2024-03-15T14:03:00Z", message: "second" }),
      event({ timestamp: "2024-03-15T14:03:22Z", message: "third" }),
    ];

    render(<TimelineView events={events} />);

    const items = screen.getAllByRole("listitem");
    expect(items).toHaveLength(3);
    expect(items[0]).toHaveTextContent("first");
    expect(items[1]).toHaveTextContent("second");
    expect(items[2]).toHaveTextContent("third");
  });

  it("shows an empty state for a window with no events", () => {
    render(<TimelineView events={[]} />);
    expect(screen.getByText(/no events/i)).toBeInTheDocument();
  });

  it("renders an anomaly:true event with an anomaly badge", () => {
    render(<TimelineView events={[event({ anomaly: true, message: "flagged" })]} />);
    expect(screen.getByText("Anomaly")).toBeInTheDocument();
  });

  it("renders anomaly:null the same as anomaly:false — no badge, no crash, no 'not anomalous' claim", () => {
    render(
      <TimelineView
        events={[event({ anomaly: null, message: "never evaluated" }), event({ anomaly: false, message: "confirmed clean" })]}
      />,
    );

    expect(screen.getByText(/never evaluated/)).toBeInTheDocument();
    expect(screen.getByText(/confirmed clean/)).toBeInTheDocument();
    expect(screen.queryByText("Anomaly")).not.toBeInTheDocument();
  });
});
