import { Navigate, useLocation } from "react-router-dom";
import { useAuth } from "./useAuth";
import "./authGuard.css";

/**
 * Guards every /admin route with the cookie-backed session probe. Despite the
 * historical name this is an authentication gate for any authenticated admin
 * (Owner or permissioned); fine-grained authorization stays server-side, and
 * permission/role gates below only mirror it for navigation and page access.
 */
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

function Forbidden({ message }) {
  return (
    <div className="auth-guard-unavailable" role="alert">
      <p className="auth-guard-unavailable__title">Not authorized.</p>
      <p className="auth-guard-unavailable__message">{message}</p>
    </div>
  );
}

/** Page guard for one catalog permission (Owner bypasses, mirroring the server). */
export function RequirePermission({ permission, children }) {
  const { status, roles, permissions } = useAuth();
  if (status === "authenticated" && !roles.includes("Owner") && !permissions.includes(permission)) {
    return <Forbidden message={`Your account does not have the ${permission} permission required for this page.`} />;
  }
  return <RequireOwner>{children}</RequireOwner>;
}

/** Page guard for one role (used for the Owner-only admin users area). */
export function RequireRole({ role, children }) {
  const { status, roles } = useAuth();
  if (status === "authenticated" && !roles.includes(role)) {
    return <Forbidden message={`This area requires the ${role} role.`} />;
  }
  return <RequireOwner>{children}</RequireOwner>;
}
