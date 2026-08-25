import { render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { IncidentDetailPage } from "./IncidentDetailPage";
import * as client from "../api/client";
import type { ReconstructResponse } from "../api/types";

vi.mock("../api/client", async () => {
  const actual = await vi.importActual<typeof import("../api/client")>("../api/client");
  return { ...actual, apiFetch: vi.fn() };
});

function renderAt(incidentId: string) {
  return render(
    <MemoryRouter
      initialEntries={[`/incidents/${incidentId}`]}
      future={{ v7_startTransition: true, v7_relativeSplatPath: true }}
    >
      <Routes>
        <Route path="/incidents/:incidentId" element={<IncidentDetailPage />} />
        <Route path="/incidents" element={<div>incident list</div>} />
      </Routes>
    </MemoryRouter>,
  );
}

const readyIncident: ReconstructResponse = {
  incidentId: "inc-1",
  window: { start: "2024-03-15T14:00:00Z", end: "2024-03-15T14:25:00Z" },
  services: ["payment-api"],
  eventCount: 1,
  anomalyCount: 0,
  discoveredBy: null,
  severity: "high",
  notes: null,
  createdAt: "2024-03-15T14:32:00Z",
  updatedAt: "2024-03-15T14:32:00Z",
  ai: { mode: "unavailable", reason: "Timeout." },
  timeline: [
    {
      timestamp: "2024-03-15T14:03:00Z",
      source: "logs",
      service: "payment-api",
      type: "info",
      message: "Application started.",
      anomaly: null,
    },
  ],
};

describe("IncidentDetailPage", () => {
  beforeEach(() => {
    vi.mocked(client.apiFetch).mockReset();
  });

  it("renders 'Incident not found' on a 404, not a generic error", async () => {
    vi.mocked(client.apiFetch).mockRejectedValue(new client.ApiError(404, "Incident 'inc-missing' not found."));

    renderAt("inc-missing");

    await waitFor(() => expect(screen.getByText(/incident not found/i)).toBeInTheDocument());
  });

  it("renders the deterministic timeline and the AI panel in separate, distinctly-labeled regions", async () => {
    vi.mocked(client.apiFetch).mockResolvedValue(readyIncident);

    renderAt("inc-1");

    await waitFor(() => expect(screen.getByText("Application started.")).toBeInTheDocument());

    const aiRegion = screen.getByLabelText("AI-generated analysis");
    expect(aiRegion).toBeInTheDocument();
    // The timeline lives under its own heading, outside the AI region.
    expect(aiRegion).not.toHaveTextContent("Application started.");
    expect(screen.getByRole("heading", { name: "Timeline" })).toBeInTheDocument();
  });
});
