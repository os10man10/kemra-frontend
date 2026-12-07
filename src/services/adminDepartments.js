// Admin departments (Category). Owner-only + CSRF. No mock data, no localStorage.
// Backend: /api/v1/admin/catalog/categories. Departments are NOT marketing collections.
import { getCsrfToken } from "./auth";

const CATEGORIES_PATH = "/api/v1/admin/catalog/categories";

export class AdminDepartmentApiError extends Error {
  constructor(message, status) {
    super(message);
    this.name = "AdminDepartmentApiError";
    this.status = status;
  }
}

async function readJson(response) {
  const text = await response.text();
  if (!text) return null;
  try { return JSON.parse(text); } catch { return null; }
}

function messageFor(status, payload) {
  const server = payload?.detail || payload?.title;
  if (server) return server;
  const firstError = payload?.errors && Object.values(payload.errors).flat().find((m) => typeof m === "string");
  if (firstError) return firstError;
  if (status === 401) return "Your Owner session has expired. Sign in again.";
  if (status === 403) return "This account cannot manage departments.";
  if (status === 404) return "The department no longer exists.";
  if (status === 409) return "This department is in use and cannot be deleted.";
  if (status === 503) return "The department service is temporarily unavailable.";
  return "The department request could not be completed.";
}

async function request(path, { method = "GET", body, csrf = true, signal } = {}) {
  const headers = { Accept: "application/json" };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  if (csrf && method !== "GET") headers["X-CSRF-TOKEN"] = await getCsrfToken();
  const response = await fetch(`${CATEGORIES_PATH}${path}`, {
    method,
    credentials: "include",
    cache: "no-store",
    signal,
    headers,
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminDepartmentApiError(messageFor(response.status, payload), response.status);
  return { payload, response };
}

export async function listAdminDepartments({ signal } = {}) {
  const { payload } = await request("", { signal, csrf: false });
  return Array.isArray(payload) ? payload : [];
}

export async function createAdminDepartment(department) {
  const { payload } = await request("", { method: "POST", body: department });
  return payload;
}

export async function updateAdminDepartment(id, department) {
  const { payload } = await request(`/${encodeURIComponent(id)}`, { method: "PUT", body: department });
  return payload;
}

export async function deleteAdminDepartment(id, { reassignProducts = false } = {}) {
  const query = reassignProducts ? "?reassignProducts=true" : "";
  await request(`/${encodeURIComponent(id)}${query}`, { method: "DELETE" });
  return true;
}
