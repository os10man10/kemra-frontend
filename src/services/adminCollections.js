// Admin marketing collections. Owner-only + CSRF. No mock data, no localStorage.
// Backend: /api/v1/admin/catalog/collections. Marketing collections are SEPARATE from
// departments/categories and are not converted into a single entity.
import { getCsrfToken } from "./auth";

const COLLECTIONS_PATH = "/api/v1/admin/catalog/collections";

export class AdminCollectionApiError extends Error {
  constructor(message, status) { super(message); this.name = "AdminCollectionApiError"; this.status = status; }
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
  if (status === 401) return "Your Owner session has expired. Sign in again.";
  if (status === 403) return "This account cannot manage collections.";
  if (status === 404) return "The collection no longer exists.";
  if (status === 409) return "This collection is in use and cannot be deleted.";
  if (status === 503) return "The collection service is temporarily unavailable.";
  return "The collection request could not be completed.";
}

async function request(path, { method = "GET", body, signal } = {}) {
  const headers = { Accept: "application/json" };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  if (method !== "GET") headers["X-CSRF-TOKEN"] = await getCsrfToken();
  const response = await fetch(`${COLLECTIONS_PATH}${path}`, {
    method, credentials: "include", cache: "no-store", signal, headers,
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminCollectionApiError(messageFor(response.status, payload), response.status);
  return { payload, response };
}

export async function listAdminCollections({ signal } = {}) {
  const { payload } = await request("", { signal });
  return Array.isArray(payload) ? payload : [];
}

export async function createAdminCollection(collection) {
  const { payload } = await request("", { method: "POST", body: collection });
  return payload;
}

export async function updateAdminCollection(id, collection) {
  const { payload } = await request(`/${encodeURIComponent(id)}`, { method: "PUT", body: collection });
  return payload;
}

export async function deleteAdminCollection(id) {
  await request(`/${encodeURIComponent(id)}`, { method: "DELETE" });
  return true;
}

export async function listCollectionProducts(id, { signal } = {}) {
  const { payload } = await request(`/${encodeURIComponent(id)}/products`, { signal });
  return Array.isArray(payload) ? payload : [];
}

export async function setCollectionProducts(id, productIds) {
  const { payload } = await request(`/${encodeURIComponent(id)}/products`, { method: "PUT", body: { productIds } });
  return Array.isArray(payload) ? payload : [];
}
