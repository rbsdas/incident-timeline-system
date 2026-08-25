import { Navigate, Outlet } from "react-router-dom";
import { useApiKey } from "./ApiKeyContext";

export function RequireApiKey() {
  const { isAuthenticated } = useApiKey();

  if (!isAuthenticated) {
    return <Navigate to="/login" replace />;
  }

  return <Outlet />;
}
