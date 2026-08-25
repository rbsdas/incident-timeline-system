import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it } from "vitest";
import { ApiKeyProvider, useApiKey } from "./ApiKeyContext";

const STORAGE_KEY = "incidentTimeline.apiKey";

function Probe() {
  const { isAuthenticated, login, logout } = useApiKey();
  return (
    <div>
      <span data-testid="status">{isAuthenticated ? "authenticated" : "anonymous"}</span>
      <button onClick={() => login("new-key")}>login</button>
      <button onClick={logout}>logout</button>
    </div>
  );
}

describe("ApiKeyContext", () => {
  beforeEach(() => {
    sessionStorage.clear();
  });

  it("starts anonymous when sessionStorage has no key", () => {
    render(
      <ApiKeyProvider>
        <Probe />
      </ApiKeyProvider>,
    );

    expect(screen.getByTestId("status")).toHaveTextContent("anonymous");
  });

  it("initializes as authenticated when sessionStorage already has a key", () => {
    sessionStorage.setItem(STORAGE_KEY, "existing-key");

    render(
      <ApiKeyProvider>
        <Probe />
      </ApiKeyProvider>,
    );

    expect(screen.getByTestId("status")).toHaveTextContent("authenticated");
  });

  it("login persists the key to sessionStorage", async () => {
    const user = userEvent.setup();
    render(
      <ApiKeyProvider>
        <Probe />
      </ApiKeyProvider>,
    );

    await user.click(screen.getByText("login"));

    expect(screen.getByTestId("status")).toHaveTextContent("authenticated");
    expect(sessionStorage.getItem(STORAGE_KEY)).toBe("new-key");
  });

  it("logout clears sessionStorage", async () => {
    sessionStorage.setItem(STORAGE_KEY, "existing-key");
    const user = userEvent.setup();
    render(
      <ApiKeyProvider>
        <Probe />
      </ApiKeyProvider>,
    );

    await user.click(screen.getByText("logout"));

    expect(screen.getByTestId("status")).toHaveTextContent("anonymous");
    expect(sessionStorage.getItem(STORAGE_KEY)).toBeNull();
  });
});
