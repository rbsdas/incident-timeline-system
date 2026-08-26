import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { NewReconstructionPage } from "./NewReconstructionPage";
import * as client from "../api/client";
import type { ReconstructResponse } from "../api/types";

vi.mock("../api/client", async () => {
  const actual = await vi.importActual<typeof import("../api/client")>("../api/client");
  return { ...actual, apiFetch: vi.fn() };
});

function renderPage() {
  return render(
    <MemoryRouter initialEntries={["/incidents/new"]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
      <Routes>
        <Route path="/incidents/new" element={<NewReconstructionPage />} />
        <Route path="/incidents/:incidentId" element={<div>incident detail</div>} />
        <Route path="/incidents" element={<div>incident list</div>} />
      </Routes>
    </MemoryRouter>,
  );
}

function fillWindow() {
  fireEvent.change(screen.getByLabelText(/window start/i), { target: { value: "2024-03-15T14:00" } });
  fireEvent.change(screen.getByLabelText(/window end/i), { target: { value: "2024-03-15T14:25" } });
}

const response: ReconstructResponse = {
  incidentId: "inc-2024-03-15-001",
  window: { start: "2024-03-15T14:00:00Z", end: "2024-03-15T14:25:00Z" },
  services: [],
  eventCount: 5,
  anomalyCount: 1,
  discoveredBy: null,
  severity: null,
  notes: null,
  createdAt: "2024-03-15T14:32:00Z",
  updatedAt: "2024-03-15T14:32:00Z",
  ai: null,
  timeline: [],
};

describe("NewReconstructionPage", () => {
  beforeEach(() => {
    vi.mocked(client.apiFetch).mockReset();
  });

  it("renders all fields", () => {
    renderPage();

    expect(screen.getByLabelText(/incident id/i)).toBeInTheDocument();
    expect(screen.getByLabelText(/source/i)).toBeInTheDocument();
    expect(screen.getByLabelText(/window start/i)).toBeInTheDocument();
    expect(screen.getByLabelText(/window end/i)).toBeInTheDocument();
    expect(screen.getByLabelText(/services/i)).toBeInTheDocument();
    expect(screen.getByLabelText(/discovered by/i)).toBeInTheDocument();
    expect(screen.getByLabelText(/severity/i)).toBeInTheDocument();
    expect(screen.getByLabelText(/notes/i)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /pull & reconstruct/i })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /cancel/i })).toBeInTheDocument();
  });

  it("disables submit until both window fields are filled", () => {
    renderPage();
    const submit = screen.getByRole("button", { name: /pull & reconstruct/i });
    expect(submit).toBeDisabled();

    fireEvent.change(screen.getByLabelText(/window start/i), { target: { value: "2024-03-15T14:00" } });
    expect(submit).toBeDisabled();

    fireEvent.change(screen.getByLabelText(/window end/i), { target: { value: "2024-03-15T14:25" } });
    expect(submit).not.toBeDisabled();
  });

  it("POSTs the create-path payload shape and navigates to the returned incident", async () => {
    vi.mocked(client.apiFetch).mockResolvedValue(response);
    renderPage();
    fillWindow();

    const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: /pull & reconstruct/i }));

    await waitFor(() => expect(screen.getByText("incident detail")).toBeInTheDocument());

    expect(client.apiFetch).toHaveBeenCalledTimes(1);
    const [path, init] = vi.mocked(client.apiFetch).mock.calls[0];
    expect(path).toBe("/incidents/reconstruct/pull");
    expect(init?.method).toBe("POST");
    const body = JSON.parse(init?.body as string);
    expect(body).toEqual({
      window: { start: new Date("2024-03-15T14:00").toISOString(), end: new Date("2024-03-15T14:25").toISOString() },
      connector: { type: "seq" },
    });
    expect(body.connector).not.toHaveProperty("collection");
    expect(body).not.toHaveProperty("incidentId");
  });

  it("splits, trims, and drops empty entries from the Services field", async () => {
    vi.mocked(client.apiFetch).mockResolvedValue(response);
    renderPage();
    fillWindow();
    fireEvent.change(screen.getByLabelText(/services/i), {
      target: { value: " payment-api ,  , order-processor,," },
    });

    const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: /pull & reconstruct/i }));

    await waitFor(() => expect(client.apiFetch).toHaveBeenCalledTimes(1));
    const [, init] = vi.mocked(client.apiFetch).mock.calls[0];
    const body = JSON.parse(init?.body as string);
    expect(body.services).toEqual(["payment-api", "order-processor"]);
  });

  it("POSTs the update-path payload with the supplied incidentId and navigates the same way", async () => {
    vi.mocked(client.apiFetch).mockResolvedValue(response);
    renderPage();
    fillWindow();
    fireEvent.change(screen.getByLabelText(/incident id/i), { target: { value: "  inc-existing-001  " } });

    const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: /pull & reconstruct/i }));

    await waitFor(() => expect(screen.getByText("incident detail")).toBeInTheDocument());
    const [, init] = vi.mocked(client.apiFetch).mock.calls[0];
    const body = JSON.parse(init?.body as string);
    expect(body.incidentId).toBe("inc-existing-001");
  });

  it("omits blank severity/notes/discoveredBy on the update path rather than sending them as empty strings", async () => {
    vi.mocked(client.apiFetch).mockResolvedValue(response);
    renderPage();
    fillWindow();
    fireEvent.change(screen.getByLabelText(/incident id/i), { target: { value: "inc-existing-001" } });
    // severity/notes/discoveredBy deliberately left blank

    const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: /pull & reconstruct/i }));

    await waitFor(() => expect(client.apiFetch).toHaveBeenCalledTimes(1));
    const [, init] = vi.mocked(client.apiFetch).mock.calls[0];
    const body = JSON.parse(init?.body as string);
    expect(body).not.toHaveProperty("severity");
    expect(body).not.toHaveProperty("notes");
    expect(body).not.toHaveProperty("discoveredBy");
  });

  it("renders the inline error banner on a 400 response", async () => {
    vi.mocked(client.apiFetch).mockRejectedValue(new client.ApiError(400, "End before start."));
    renderPage();
    fillWindow();

    const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: /pull & reconstruct/i }));

    await waitFor(() => expect(screen.getByText("End before start.")).toBeInTheDocument());
  });

  it("renders custom copy for a 404 response", async () => {
    vi.mocked(client.apiFetch).mockRejectedValue(new client.ApiError(404, "Incident not found."));
    renderPage();
    fillWindow();
    fireEvent.change(screen.getByLabelText(/incident id/i), { target: { value: "inc-missing" } });

    const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: /pull & reconstruct/i }));

    await waitFor(() =>
      expect(
        screen.getByText('No incident found with ID "inc-missing". Leave the field blank to create a new one.'),
      ).toBeInTheDocument(),
    );
  });

  it.each([502, 504, 422, 413])("renders the server message generically on a %i response", async (status) => {
    vi.mocked(client.apiFetch).mockRejectedValue(new client.ApiError(status, `Server said ${status}.`));
    renderPage();
    fillWindow();

    const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: /pull & reconstruct/i }));

    await waitFor(() => expect(screen.getByText(`Server said ${status}.`)).toBeInTheDocument());
  });

  it("shows a spinner and the initial status label while submitting", async () => {
    let resolvePending: (value: ReconstructResponse) => void = () => {};
    vi.mocked(client.apiFetch).mockImplementation(
      () => new Promise<ReconstructResponse>((resolve) => { resolvePending = resolve; }),
    );
    renderPage();
    fillWindow();

    const user = userEvent.setup();
    const submitClick = user.click(screen.getByRole("button", { name: /pull & reconstruct/i }));

    await waitFor(() => expect(document.querySelector(".spinner")).toBeInTheDocument());
    expect(screen.getByRole("button")).toHaveTextContent("Pulling & reconstructing...");

    resolvePending(response);
    await submitClick;
    await waitFor(() => expect(screen.getByText("incident detail")).toBeInTheDocument());
  });

  it("switches to a staged status message after several seconds of still submitting", async () => {
    // fireEvent, not userEvent, deliberately: userEvent's simulated pointer
    // press/release relies on its own internal setTimeout waits, which
    // deadlock against a scoped-fake-timer clock. fireEvent dispatches
    // synchronously with no timer of its own, so it doesn't have that
    // problem. Scoped to setTimeout/clearTimeout only — faking
    // queueMicrotask/rAF too (vi.useFakeTimers()'s default) freezes React
    // 18's own scheduler and hangs the test.
    try {
      vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout"] });
      let resolvePending: (value: ReconstructResponse) => void = () => {};
      vi.mocked(client.apiFetch).mockImplementation(
        () => new Promise<ReconstructResponse>((resolve) => { resolvePending = resolve; }),
      );
      renderPage();
      fillWindow();

      fireEvent.click(screen.getByRole("button", { name: /pull & reconstruct/i }));
      expect(screen.getByRole("button")).toHaveTextContent("Pulling & reconstructing...");

      await act(async () => {
        await vi.advanceTimersByTimeAsync(3000);
      });
      expect(screen.getByRole("button")).toHaveTextContent(/still working/i);

      await act(async () => {
        resolvePending(response);
        await vi.runOnlyPendingTimersAsync();
      });
    } finally {
      vi.useRealTimers();
    }
  });

  it("navigates to /incidents when Cancel is clicked", async () => {
    renderPage();

    const user = userEvent.setup();
    await user.click(screen.getByRole("link", { name: /cancel/i }));

    await waitFor(() => expect(screen.getByText("incident list")).toBeInTheDocument());
  });
});
