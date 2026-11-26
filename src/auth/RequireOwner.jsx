import { Navigate, useLocation } from "react-router-dom";
import { useAuth } from "./useAuth";
import "./authGuard.css";

/** Guards every /admin route with the cookie-backed session probe. */
export default function RequireOwner({ children }) {
  const { status, error, refreshSession } = useAuth();
  const location = useLocation();

  if (status === "checking") {
    return (
      <div className="auth-guard-loading" role="status" aria-live="polite">
        <span className="auth-guard-spinner" aria-hidden="true" />
        Checking your admin session…
      </div>
    );
  }

  if (status === "unavailable") {
    return (
      <div className="auth-guard-unavailable" role="alert">
        <p className="auth-guard-unavailable__title">We couldn’t check your admin session.</p>
        <p className="auth-guard-unavailable__message">{error}</p>
        <button
          className="auth-guard-unavailable__retry"
          type="button"
          onClick={() => void refreshSession()}
        >
          Try again
        </button>
      </div>
    );
  }

  // Only a confirmed 401 leads to login; an outage keeps the visitor here with a retry.
  if (status === "anonymous") {
    return <Navigate to="/login" replace state={{ from: location }} />;
  }

  return children;
}
