import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { LoginPage } from "./LoginPage";
import { ApiKeyProvider } from "../auth/ApiKeyContext";
import * as client from "../api/client";

vi.mock("../api/client", async () => {
  const actual = await vi.importActual<typeof import("../api/client")>("../api/client");
  return {
    ...actual,
    validateApiKey: vi.fn(),
  };
});

function renderLoginPage() {
  return render(
    <MemoryRouter
      initialEntries={["/login"]}
      future={{ v7_startTransition: true, v7_relativeSplatPath: true }}
    >
      <ApiKeyProvider>
        <Routes>
          <Route path="/login" element={<LoginPage />} />
          <Route path="/incidents" element={<div>incident list</div>} />
        </Routes>
      </ApiKeyProvider>
    </MemoryRouter>,
  );
}

describe("LoginPage — validate-then-store", () => {
  beforeEach(() => {
    sessionStorage.clear();
    vi.mocked(client.validateApiKey).mockReset();
  });

  it("stores the key and redirects only after a successful validation probe", async () => {
    vi.mocked(client.validateApiKey).mockResolvedValue(true);
    const user = userEvent.setup();
    renderLoginPage();

    await user.type(screen.getByLabelText(/api key/i), "right-key");
    await user.click(screen.getByRole("button", { name: /sign in/i }));

    await waitFor(() => expect(screen.getByText("incident list")).toBeInTheDocument());
    expect(sessionStorage.getItem("incidentTimeline.apiKey")).toBe("right-key");
  });

  it("shows an inline error and stores nothing on an invalid key — no redirect", async () => {
    vi.mocked(client.validateApiKey).mockResolvedValue(false);
    const user = userEvent.setup();
    renderLoginPage();

    await user.type(screen.getByLabelText(/api key/i), "wrong-key");
    await user.click(screen.getByRole("button", { name: /sign in/i }));

    await waitFor(() => expect(screen.getByText(/invalid api key/i)).toBeInTheDocument());
    expect(sessionStorage.getItem("incidentTimeline.apiKey")).toBeNull();
    expect(screen.queryByText("incident list")).not.toBeInTheDocument();
  });

  it("shows an inline error and stores nothing when the probe itself fails (network/5xx)", async () => {
    vi.mocked(client.validateApiKey).mockRejectedValue(new client.ApiError(500, "boom"));
    const user = userEvent.setup();
    renderLoginPage();

    await user.type(screen.getByLabelText(/api key/i), "any-key");
    await user.click(screen.getByRole("button", { name: /sign in/i }));

    await waitFor(() => expect(screen.getByText("boom")).toBeInTheDocument());
    expect(sessionStorage.getItem("incidentTimeline.apiKey")).toBeNull();
  });
});
