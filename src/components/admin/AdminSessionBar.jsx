import { useState } from "react";
import { FaSignOutAlt } from "react-icons/fa";
import { useNavigate } from "react-router-dom";
import { useAuth } from "../../auth/useAuth";
import { getCsrfToken, signOutOwner } from "../../services/auth";
import "./AdminSessionBar.css";

/** Slim session control shown once for every /admin page, without changing their layout. */
export default function AdminSessionBar() {
  const { markAnonymous } = useAuth();
  const navigate = useNavigate();
  const [isBusy, setIsBusy] = useState(false);
  const [message, setMessage] = useState(null);

  async function handleSignOut() {
    setIsBusy(true);
    setMessage(null);
    try {
      // Tokens are identity-bound, so request the current one before signing out.
      const csrfToken = await getCsrfToken();
      await signOutOwner(csrfToken);
      markAnonymous();
      navigate("/login", { replace: true });
    } catch {
      setMessage("Sign out failed. Please try again.");
    } finally {
      setIsBusy(false);
    }
  }

  return (
    <div className="admin-session-bar">
      <span className="admin-session-bar__label">Owner session</span>
      {message && (
        <span className="admin-session-bar__error" role="alert">
          {message}
        </span>
      )}
      <button
        className="admin-session-bar__button"
        type="button"
        onClick={handleSignOut}
        disabled={isBusy}
      >
        <FaSignOutAlt aria-hidden="true" />
        {isBusy ? "Signing out…" : "Sign out"}
      </button>
    </div>
  );
}
