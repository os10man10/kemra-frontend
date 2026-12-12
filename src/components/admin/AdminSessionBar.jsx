import { useState } from "react";
import { FaSignOutAlt } from "react-icons/fa";
import { FiArrowUpRight } from "react-icons/fi";
import { Link } from "react-router-dom";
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
      // Clear app-owned browser storage so a shared device does not leak the
      // previous session's cart/discount/demo data to the next user.
      for (const key of [
        "kemra-demo-cart",
        "kemra-demo-cart-discount",
        "kemra-demo-favorites",
        "kemra-demo-ratings",
        "kemra-admin-demo-banners",
        "kemra-admin-demo-catalog",
        "kemra-admin-demo-store-settings",
      ]) {
        try { window.localStorage.removeItem(key); } catch { /* storage unavailable */ }
      }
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
      <Link className="admin-session-brand" to="/admin" aria-label="Kemra admin dashboard">
        <img src="/kemra-logo.svg" alt="" />
        <span><strong>KEMRA</strong><small>STORE ADMIN</small></span>
        <FiArrowUpRight aria-hidden="true" />
      </Link>
      <div className="admin-session-bar__account">
        <span className="admin-session-bar__owner-dot" aria-hidden="true" />
        <span className="admin-session-bar__label">Owner session</span>
        {message && <span className="admin-session-bar__error" role="alert">{message}</span>}
        <button className="admin-session-bar__button" type="button" onClick={handleSignOut} disabled={isBusy}>
          <FaSignOutAlt aria-hidden="true" />{isBusy ? "Signing out…" : "Sign out"}
        </button>
      </div>
    </div>
  );
}
