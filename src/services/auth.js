// Admin auth calls stay on the Vite proxy's relative /api paths. Cookies are sent with
// credentials: "include"; no token, cookie or password is stored in browser storage.
const AUTH_PATH = "/api/v1/admin/auth";

export class AuthError extends Error {
  constructor(message, status) {
    super(message);
    this.name = "AuthError";
    this.status = status;
  }
}

function messageFor(status) {
  if (status === 401) return "The email or password is incorrect.";
  if (status === 403) return "This account cannot access the admin area.";
  if (status === 429) return "Too many sign-in attempts. Please wait a minute and try again.";
  if (status >= 500) return "The sign-in service is temporarily unavailable. Please try again.";
  return "The request could not be completed. Please try again.";
}

async function readJson(response) {
  const text = await response.text();
  if (!text) return null;
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}

export async function getCsrfToken() {
  const response = await fetch(`${AUTH_PATH}/csrf`, {
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json" },
  });
  if (!response.ok) throw new AuthError(messageFor(response.status), response.status);

  const payload = await readJson(response);
  if (!payload?.token) throw new AuthError(messageFor(response.status), response.status);
  return payload.token;
}

export async function signInOwner(email, password, csrfToken) {
  const response = await fetch(`${AUTH_PATH}/login`, {
    method: "POST",
    credentials: "include",
    headers: {
      Accept: "application/json",
      "Content-Type": "application/json",
      "X-CSRF-TOKEN": csrfToken,
    },
    body: JSON.stringify({ email, password }),
  });
  if (!response.ok) throw new AuthError(messageFor(response.status), response.status);
  return readJson(response);
}

/**
 * Returns null only for a confirmed HTTP 401. Any other response must be a valid session
 * payload with authenticated:true; an empty, malformed or negative payload is a generic
 * failure so the UI cannot mistake it for an anonymous visitor.
 */
export async function getSession() {
  const response = await fetch(`${AUTH_PATH}/session`, {
    credentials: "include",
    headers: { Accept: "application/json" },
  });
  if (response.status === 401) return null;
  if (!response.ok) throw new AuthError(messageFor(response.status), response.status);

  const payload = await readJson(response);
  if (payload?.authenticated !== true) {
    throw new AuthError(messageFor(response.status), response.status);
  }
  return payload;
}

export async function signOutOwner(csrfToken) {
  const response = await fetch(`${AUTH_PATH}/logout`, {
    method: "POST",
    credentials: "include",
    headers: {
      Accept: "application/json",
      "X-CSRF-TOKEN": csrfToken,
    },
  });
  if (!response.ok) throw new AuthError(messageFor(response.status), response.status);
  return readJson(response);
}
