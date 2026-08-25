const API_KEY_STORAGE_KEY = "incidentTimeline.apiKey";
const API_BASE = "/api";

// sessionStorage, not localStorage, deliberately: this key is a single shared
// bearer credential for the whole backend (no per-user scoping, no server-side
// revocation), so anything that persists it indefinitely widens an XSS/
// dependency-compromise exposure window to "until someone manually rotates the
// key." Clearing on tab close bounds that exposure to the current tab's life.
export function getStoredApiKey(): string | null {
  return sessionStorage.getItem(API_KEY_STORAGE_KEY);
}

export function setStoredApiKey(apiKey: string): void {
  sessionStorage.setItem(API_KEY_STORAGE_KEY, apiKey);
}

export function clearStoredApiKey(): void {
  sessionStorage.removeItem(API_KEY_STORAGE_KEY);
}

export class ApiError extends Error {
  status: number;

  constructor(status: number, message: string) {
    super(message);
    this.name = "ApiError";
    this.status = status;
  }
}

// No 401 handling here on purpose — used directly by the login probe so a bad
// key surfaces as an inline form error instead of apiFetch's global
// clear-key-and-redirect behavior.
async function rawFetch(path: string, apiKey: string, init: RequestInit = {}): Promise<Response> {
  return fetch(`${API_BASE}${path}`, {
    ...init,
    headers: {
      ...init.headers,
      "X-Api-Key": apiKey,
    },
  });
}

// LoginPage's validate-then-store probe: fires a real GET /incidents with the
// entered key *before* anything is persisted. Returns false on 401 (bad key,
// nothing stored). Throws ApiError on any other non-OK response or a network
// failure, so LoginPage can distinguish "wrong key" from "couldn't reach it."
export async function validateApiKey(apiKey: string): Promise<boolean> {
  const response = await rawFetch("/incidents", apiKey);
  if (response.status === 401) return false;
  if (!response.ok) {
    throw new ApiError(response.status, `Unexpected response validating key: ${response.status}`);
  }
  return true;
}

// Standard authenticated request path for every page after login. A 401 here
// means the stored key was rejected (revoked/rotated mid-session, or storage
// was empty) — clear it and bounce to /login rather than surfacing a raw
// error the user has no way to explain.
export async function apiFetch<T>(path: string, init: RequestInit = {}): Promise<T> {
  const apiKey = getStoredApiKey();
  if (!apiKey) {
    clearStoredApiKey();
    window.location.assign("/login");
    throw new ApiError(401, "No API key stored.");
  }

  const response = await rawFetch(path, apiKey, init);

  if (response.status === 401) {
    clearStoredApiKey();
    window.location.assign("/login");
    throw new ApiError(401, "API key rejected.");
  }

  if (!response.ok) {
    let message = `Request failed: ${response.status}`;
    try {
      const body = (await response.json()) as { error?: string };
      if (body?.error) message = body.error;
    } catch {
      // response body wasn't JSON — keep the generic message
    }
    throw new ApiError(response.status, message);
  }

  if (response.status === 204) {
    return undefined as T;
  }
  return (await response.json()) as T;
}
