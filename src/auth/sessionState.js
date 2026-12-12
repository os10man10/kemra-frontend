// Only getSession()'s null (a confirmed 401) means anonymous. A network failure, a 5xx,
// or any successful but unexpected payload means the probe could not be completed, so the
// UI must offer a retry instead of redirecting to /login.
export const SESSION_UNAVAILABLE_MESSAGE =
  "The admin session could not be checked right now. Please try again.";

function stringList(value) {
  return Array.isArray(value) ? value.filter((item) => typeof item === "string") : [];
}

export function classifySession(session, error) {
  if (error) return { status: "unavailable", error: SESSION_UNAVAILABLE_MESSAGE, roles: [], permissions: [] };
  if (session === null) return { status: "anonymous", error: null, roles: [], permissions: [] };
  if (session?.authenticated === true) {
    return {
      status: "authenticated",
      error: null,
      roles: stringList(session.roles),
      permissions: stringList(session.permissions),
    };
  }
  return { status: "unavailable", error: SESSION_UNAVAILABLE_MESSAGE, roles: [], permissions: [] };
}
