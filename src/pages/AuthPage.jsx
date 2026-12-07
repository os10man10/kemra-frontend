import { useState } from "react";
import { FaEye, FaEyeSlash, FaArrowLeft } from "react-icons/fa";
import { Link, useLocation, useNavigate } from "react-router-dom";
import { useAuth } from "../auth/useAuth";
import { getCsrfToken, signInOwner } from "../services/auth";
import "./auth.css";

function PasswordInput({ autoComplete, placeholder }) {
  const [isVisible, setIsVisible] = useState(false);

  return (
    <span className="password-input-wrap">
      <input
        type={isVisible ? "text" : "password"}
        name="password"
        autoComplete={autoComplete}
        placeholder={placeholder}
        required
      />
      <button
        className="password-toggle"
        type="button"
        onClick={() => setIsVisible((visible) => !visible)}
        aria-label={isVisible ? "Hide password" : "Show password"}
        title={isVisible ? "Hide password" : "Show password"}
      >
        {isVisible ? <FaEyeSlash /> : <FaEye />}
      </button>
    </span>
  );
}

/** Owner-only sign-in. There is deliberately no public registration flow here. */
function AuthPage() {
  const [formMessage, setFormMessage] = useState(null);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const { refreshSession } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();

  const requestedFrom = location.state?.from;
  const returnTo = requestedFrom?.pathname
    ? `${requestedFrom.pathname}${requestedFrom.search ?? ""}`
    : "/admin";

  async function handleSubmit(event) {
    event.preventDefault();
    const form = event.currentTarget;
    const formData = new FormData(form);
    const email = String(formData.get("email") ?? "").trim();
    const password = String(formData.get("password") ?? "");

    setFormMessage(null);
    setIsSubmitting(true);

    try {
      const csrfToken = await getCsrfToken();
      await signInOwner(email, password, csrfToken);

      // Intentional, not incidental: session changed on login, so refresh both the
      // antiforgery cookie and request token bound to the new identity. No returned
      // token is needed here; protected admin calls fetch their current token per operation.
      await getCsrfToken();
      const authenticated = await refreshSession();
      if (!authenticated) {
        setFormMessage({
          type: "error",
          text: "Sign-in could not be confirmed. Please try again.",
        });
        return;
      }

      form.reset();
      navigate(returnTo, { replace: true });
    } catch (error) {
      setFormMessage({
        type: "error",
        text: error?.message || "Sign-in failed. Please try again.",
      });
    } finally {
      setIsSubmitting(false);
    }
  }

  return (
    <section className="auth-page">
      <Link className="auth-home-link" to="/">
        <FaArrowLeft aria-hidden="true" />
        <span>Back to home</span>
      </Link>
      <div className="auth-card">
        <p className="auth-eyebrow">Kemra admin</p>
        <h2>Owner sign in</h2>
        <p className="auth-intro">Sign in to manage the Kemra store.</p>

        <form className="auth-form" onSubmit={handleSubmit} onInput={() => setFormMessage(null)}>
          <label>
            Email
            <input type="email" name="email" autoComplete="email" placeholder="you@example.com" required />
          </label>
          <label>
            Password
            <PasswordInput autoComplete="current-password" placeholder="Your password" />
          </label>
          <button className="auth-submit" type="submit" disabled={isSubmitting}>
            {isSubmitting ? "Signing in…" : "Sign in"}
          </button>
          {formMessage && (
            <p
              className={`auth-form-message is-${formMessage.type}`}
              role={formMessage.type === "error" ? "alert" : "status"}
            >
              {formMessage.text}
            </p>
          )}
        </form>
      </div>
    </section>
  );
}

export default AuthPage;
