import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { IncidentListPage } from "./IncidentListPage";
import * as client from "../api/client";
import type { IncidentSummaryDto } from "../api/types";

vi.mock("../api/client", async () => {
  const actual = await vi.importActual<typeof import("../api/client")>("../api/client");
  return { ...actual, apiFetch: vi.fn() };
});

function summary(overrides: Partial<IncidentSummaryDto>): IncidentSummaryDto {
  return {
    incidentId: "inc-1",
    window: { start: "2024-03-15T14:00:00Z", end: "2024-03-15T14:25:00Z" },
    services: ["payment-api"],
    eventCount: 32,
    anomalyCount: 13,
    severity: "high",
    discoveredBy: "dan@company.com",
    createdAt: "2024-03-15T14:32:00Z",
    updatedAt: "2024-03-15T14:32:00Z",
    aiMode: "confident",
    ...overrides,
  };
}

describe("IncidentListPage", () => {
  beforeEach(() => {
    vi.mocked(client.apiFetch).mockReset();
  });

  it("renders an empty state — not an error — for an empty array response", async () => {
    vi.mocked(client.apiFetch).mockResolvedValue([]);

    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <IncidentListPage />
      </MemoryRouter>,
    );

    await waitFor(() => expect(screen.getByText(/no incidents yet/i)).toBeInTheDocument());
    expect(screen.queryByText(/failed/i)).not.toBeInTheDocument();
  });

  it("renders a New Reconstruction link to /incidents/new", async () => {
    vi.mocked(client.apiFetch).mockResolvedValue([]);

    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <IncidentListPage />
      </MemoryRouter>,
    );

    await waitFor(() => expect(screen.getByText(/no incidents yet/i)).toBeInTheDocument());
    const link = screen.getByRole("link", { name: /new reconstruction/i });
    expect(link).toHaveAttribute("href", "/incidents/new");
  });

  it("renders incident rows from the API", async () => {
    vi.mocked(client.apiFetch).mockResolvedValue([summary({ incidentId: "inc-2024-03-15-001" })]);

    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <IncidentListPage />
      </MemoryRouter>,
    );

    await waitFor(() => expect(screen.getByText("inc-2024-03-15-001")).toBeInTheDocument());
  });

  it("shows an error banner with retry on fetch failure", async () => {
    vi.mocked(client.apiFetch).mockRejectedValueOnce(new client.ApiError(500, "Internal error."));

    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <IncidentListPage />
      </MemoryRouter>,
    );

    await waitFor(() => expect(screen.getByText("Internal error.")).toBeInTheDocument());

    vi.mocked(client.apiFetch).mockResolvedValueOnce([]);
    const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: /retry/i }));

    await waitFor(() => expect(screen.getByText(/no incidents yet/i)).toBeInTheDocument());
  });
});
