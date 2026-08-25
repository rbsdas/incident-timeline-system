import { render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { describe, expect, it } from "vitest";
import { RequireApiKey } from "./RequireApiKey";
import { ApiKeyProvider } from "./ApiKeyContext";

function renderAt(path: string) {
  return render(
    <MemoryRouter
      initialEntries={[path]}
      future={{ v7_startTransition: true, v7_relativeSplatPath: true }}
    >
      <ApiKeyProvider>
        <Routes>
          <Route path="/login" element={<div>login page</div>} />
          <Route element={<RequireApiKey />}>
            <Route path="/incidents" element={<div>protected content</div>} />
          </Route>
        </Routes>
      </ApiKeyProvider>
    </MemoryRouter>,
  );
}

describe("RequireApiKey", () => {
  it("redirects to /login when no key is stored", () => {
    sessionStorage.clear();
    renderAt("/incidents");

    expect(screen.getByText("login page")).toBeInTheDocument();
    expect(screen.queryByText("protected content")).not.toBeInTheDocument();
  });

  it("renders the protected route when a key is stored", () => {
    sessionStorage.setItem("incidentTimeline.apiKey", "a-key");
    renderAt("/incidents");

    expect(screen.getByText("protected content")).toBeInTheDocument();
  });
});
