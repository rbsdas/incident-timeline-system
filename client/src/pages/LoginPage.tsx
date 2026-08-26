import { useState, type FormEvent } from "react";
import { useNavigate } from "react-router-dom";
import { ApiError, validateApiKey } from "../api/client";
import { useApiKey } from "../auth/ApiKeyContext";

export function LoginPage() {
  const { login } = useApiKey();
  const navigate = useNavigate();
  const [keyInput, setKeyInput] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  async function handleSubmit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setSubmitting(true);

    try {
      // Validate-then-store: fire a real probe with the entered key before
      // persisting anything, so a wrong key never gets past this form and a
      // bounce back to /login always comes with a visible reason.
      const isValid = await validateApiKey(keyInput);
      if (!isValid) {
        setError("Invalid API key.");
        return;
      }
      login(keyInput);
      navigate("/incidents", { replace: true });
    } catch (err) {
      const message = err instanceof ApiError ? err.message : "Could not reach the API. Try again.";
      setError(message);
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <main>
      <div className="card" style={{ maxWidth: "380px", margin: "3rem auto" }}>
        <h1 style={{ fontSize: "1.5rem", marginTop: 0 }}>Incident Timeline</h1>
        <form onSubmit={handleSubmit}>
          {error && <div className="error-banner">{error}</div>}
          <div className="field">
            <label htmlFor="api-key">API key</label>
            <input
              id="api-key"
              type="password"
              autoComplete="off"
              value={keyInput}
              onChange={(event) => setKeyInput(event.target.value)}
              required
            />
          </div>
          <button className="btn-primary" type="submit" disabled={submitting || keyInput.length === 0}>
            {submitting ? "Checking..." : "Sign in"}
          </button>
        </form>
      </div>
    </main>
  );
}
