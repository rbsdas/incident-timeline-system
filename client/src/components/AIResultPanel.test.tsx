import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { AIResultPanel } from "./AIResultPanel";
import type { AIResult } from "../api/types";

describe("AIResultPanel", () => {
  it("renders confident mode with summary and hypotheses", () => {
    const ai: AIResult = {
      mode: "confident",
      summary: "A deployment triggered a queue depth spike.",
      rootCauseHypotheses: [
        {
          rank: 1,
          confidence: "high",
          description: "Connection pool misconfiguration.",
          triggerEvent: { timestamp: "2024-03-15T14:03:00Z", service: "payment-api", type: "deploy_start" },
        },
      ],
      truncatedEventCount: null,
      referenceIncidents: null,
    };

    render(<AIResultPanel ai={ai} />);

    expect(screen.getByText(/confident/i)).toBeInTheDocument();
    expect(screen.getByText(/queue depth spike/)).toBeInTheDocument();
    expect(screen.getByText(/Connection pool misconfiguration/)).toBeInTheDocument();
  });

  it("renders humble mode with reason and missing signal, never a summary", () => {
    const ai: AIResult = {
      mode: "humble",
      reason: "Signal quality below the confident-mode threshold.",
      missingSignal: "No deployment event in window.",
    };

    render(<AIResultPanel ai={ai} />);

    expect(screen.getByText(/humble/i)).toBeInTheDocument();
    expect(screen.getByText(/Signal quality below/)).toBeInTheDocument();
    expect(screen.getByText(/No deployment event/)).toBeInTheDocument();
  });

  it("renders unavailable mode with the curated reason", () => {
    const ai: AIResult = {
      mode: "unavailable",
      reason: "AI provider rate limit exceeded.",
    };

    render(<AIResultPanel ai={ai} />);

    expect(screen.getByText(/unavailable/i)).toBeInTheDocument();
    expect(screen.getByText(/rate limit exceeded/)).toBeInTheDocument();
  });

  it("renders a not-run state when ai is null", () => {
    render(<AIResultPanel ai={null} />);
    expect(screen.getByText(/never run/i)).toBeInTheDocument();
  });

  it("always renders inside its own labeled, distinct container — the deterministic/AI separation Feature 18 requires", () => {
    const ai: AIResult = { mode: "unavailable", reason: "Timeout." };
    render(<AIResultPanel ai={ai} />);

    const region = screen.getByLabelText("AI-generated analysis");
    expect(region.tagName).toBe("SECTION");
  });
});
