import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError, apiFetch, getStoredApiKey, setStoredApiKey, validateApiKey } from "./client";

function mockFetchOnce(status: number, body: unknown = {}) {
  globalThis.fetch = vi.fn().mockResolvedValue({
    ok: status >= 200 && status < 300,
    status,
    json: async () => body,
  } as Response);
}

describe("apiFetch", () => {
  beforeEach(() => {
    sessionStorage.clear();
  });

  it("attaches the stored X-Api-Key header", async () => {
    setStoredApiKey("secret-key");
    mockFetchOnce(200, { hello: "world" });

    await apiFetch("/incidents");

    const call = (globalThis.fetch as ReturnType<typeof vi.fn>).mock.calls[0];
    const init = call[1] as RequestInit;
    expect((init.headers as Record<string, string>)["X-Api-Key"]).toBe("secret-key");
  });

  it("clears the stored key and redirects to /login on 401", async () => {
    setStoredApiKey("stale-key");
    mockFetchOnce(401, { error: "Missing or invalid API key." });

    const assign = vi.fn();
    Object.defineProperty(window, "location", { value: { assign }, writable: true, configurable: true });

    await expect(apiFetch("/incidents")).rejects.toThrow(ApiError);

    expect(getStoredApiKey()).toBeNull();
    expect(assign).toHaveBeenCalledWith("/login");
  });

  it("throws ApiError with the server's message on a non-401 failure", async () => {
    setStoredApiKey("secret-key");
    mockFetchOnce(500, { error: "boom" });

    await expect(apiFetch("/incidents")).rejects.toThrow("boom");
  });
});

describe("validateApiKey", () => {
  it("returns false on 401 without storing anything", async () => {
    mockFetchOnce(401, { error: "Missing or invalid API key." });

    const result = await validateApiKey("wrong-key");

    expect(result).toBe(false);
    expect(getStoredApiKey()).toBeNull();
  });

  it("returns true on a successful probe", async () => {
    mockFetchOnce(200, []);

    const result = await validateApiKey("right-key");

    expect(result).toBe(true);
  });
});
