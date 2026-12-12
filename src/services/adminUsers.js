// Admin user management. Owner-only + CSRF. No mock data, no localStorage.
// Backend: /api/v1/admin/users (list/create, enable/disable, roles, role permissions).
import { getCsrfToken } from "./auth";

const USERS_PATH = "/api/v1/admin/users";

// Mirrors the backend permission catalog (AdminPermissions.All); the server remains
// authoritative and rejects unknown permission values.
export const ADMIN_PERMISSIONS = [
  "catalog.read",
  "catalog.write",
  "orders.read",
  "orders.update",
  "discounts.read",
  "discounts.write",
  "banners.read",
  "banners.write",
  "media.read",
  "media.write",
  "settings.read",
  "settings.write",
  "customers.read",
  "customers.write",
  "suppliers.read",
  "suppliers.write",
];

export class AdminUserApiError extends Error {
  constructor(message, status) { super(message); this.name = "AdminUserApiError"; this.status = status; }
}

async function readJson(response) {
  const text = await response.text();
  if (!text) return null;
  try { return JSON.parse(text); } catch { return null; }
}

function messageFor(status, payload) {
  // Never echo free-form server detail/title text to the UI; field errors + status mapping only.
  const firstError = payload?.errors && Object.values(payload.errors).flat().find((m) => typeof m === "string");
  if (firstError) return firstError;
  if (status === 401) return "Your admin session has expired. Sign in again.";
  if (status === 403) return "This account cannot manage admin users.";
  if (status === 503) return "The admin users service is temporarily unavailable.";
  return "The admin user request could not be completed.";
}

async function request(path, { method = "GET", body, signal } = {}) {
  const headers = { Accept: "application/json" };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  if (method !== "GET") headers["X-CSRF-TOKEN"] = await getCsrfToken();
  const response = await fetch(`${USERS_PATH}${path}`, {
    method, credentials: "include", cache: "no-store", signal, headers,
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminUserApiError(messageFor(response.status, payload), response.status);
  return payload;
}

export async function listAdminUsers({ signal } = {}) {
  const payload = await request("", { signal });
  return Array.isArray(payload) ? payload : [];
}

export async function createAdminUser(input) {
  return request("", { method: "POST", body: input });
}

export async function disableAdminUser(id) {
  return request(`/${encodeURIComponent(id)}/disable`, { method: "POST" });
}

// Owner-initiated password reset (PH02). There is deliberately no
// self-service change/reset for employee accounts anywhere in the API.
export async function resetAdminUserPassword(id, newPassword) {
  return request(`/${encodeURIComponent(id)}/reset-password`, { method: "POST", body: { newPassword } });
}

export async function enableAdminUser(id) {
  return request(`/${encodeURIComponent(id)}/enable`, { method: "POST" });
}

export async function setAdminUserRoles(id, roles) {
  return request(`/${encodeURIComponent(id)}/roles`, { method: "PUT", body: { roles } });
}

export async function grantRolePermissions(roleName, permissions) {
  return request("/roles/permissions", { method: "POST", body: { roleName, permissions } });
}

export async function revokeRolePermissions(roleName, permissions) {
  return request("/roles/permissions/revoke", { method: "POST", body: { roleName, permissions } });
}
