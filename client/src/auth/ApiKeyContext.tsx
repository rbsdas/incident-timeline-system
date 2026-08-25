import { createContext, useCallback, useContext, useMemo, useState, type ReactNode } from "react";
import { clearStoredApiKey, getStoredApiKey, setStoredApiKey } from "../api/client";

interface ApiKeyContextValue {
  isAuthenticated: boolean;
  login: (apiKey: string) => void;
  logout: () => void;
}

const ApiKeyContext = createContext<ApiKeyContextValue | undefined>(undefined);

export function ApiKeyProvider({ children }: { children: ReactNode }) {
  const [apiKey, setApiKey] = useState<string | null>(() => getStoredApiKey());

  // Only ever called after LoginPage's validate-then-store probe has already
  // confirmed the key against the real API — this never stores an unverified key.
  const login = useCallback((key: string) => {
    setStoredApiKey(key);
    setApiKey(key);
  }, []);

  const logout = useCallback(() => {
    clearStoredApiKey();
    setApiKey(null);
  }, []);

  const value = useMemo<ApiKeyContextValue>(
    () => ({ isAuthenticated: apiKey !== null, login, logout }),
    [apiKey, login, logout],
  );

  return <ApiKeyContext.Provider value={value}>{children}</ApiKeyContext.Provider>;
}

export function useApiKey(): ApiKeyContextValue {
  const ctx = useContext(ApiKeyContext);
  if (!ctx) {
    throw new Error("useApiKey must be used within an ApiKeyProvider");
  }
  return ctx;
}
