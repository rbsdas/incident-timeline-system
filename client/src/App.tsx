import { Navigate, Route, Routes } from "react-router-dom";
import { RequireApiKey } from "./auth/RequireApiKey";
import { useApiKey } from "./auth/ApiKeyContext";
import { LoginPage } from "./pages/LoginPage";
import { IncidentListPage } from "./pages/IncidentListPage";
import { IncidentDetailPage } from "./pages/IncidentDetailPage";
import { NewReconstructionPage } from "./pages/NewReconstructionPage";

function TopBar() {
  const { isAuthenticated, logout } = useApiKey();
  return (
    <header className="top-bar">
      <span className="brand">Incident Timeline</span>
      {isAuthenticated && <button onClick={logout}>Sign out</button>}
    </header>
  );
}

export function App() {
  return (
    <div className="app-shell">
      <TopBar />
      <Routes>
        <Route path="/login" element={<LoginPage />} />
        <Route element={<RequireApiKey />}>
          <Route path="/incidents" element={<IncidentListPage />} />
          <Route path="/incidents/new" element={<NewReconstructionPage />} />
          <Route path="/incidents/:incidentId" element={<IncidentDetailPage />} />
        </Route>
        <Route path="/" element={<Navigate to="/incidents" replace />} />
        <Route path="*" element={<Navigate to="/incidents" replace />} />
      </Routes>
    </div>
  );
}
