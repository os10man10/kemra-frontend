// Admin supplier master data (Batch 1). Real backend only: CSRF + credentials
// on every call, If-Match/ETag on versioned mutations, no localStorage substitute.
import { getCsrfToken } from "./auth";

const SUPPLIERS_PATH = "/api/v1/admin/suppliers";

export class AdminSupplierApiError extends Error {
  constructor(message, status) { super(message); this.name = "AdminSupplierApiError"; this.status = status; }
}

async function readJson(response) {
  const text = await response.text();
  if (!text) return null;
  try { return JSON.parse(text); } catch { return null; }
}

function messageFor(status, payload) {
  const firstError = payload?.errors && Object.values(payload.errors).flat().find((m) => typeof m === "string");
  if (firstError) return firstError;
  if (status === 400) return "The supplier request is invalid. Check the highlighted values.";
  if (status === 401) return "Your admin session has expired. Sign in again.";
  if (status === 403) return "This account does not have permission to manage suppliers.";
  if (status === 404) return "The supplier could not be found.";
  if (status === 409) return "This conflicts with the current supplier data. Reload and try again.";
  if (status === 412) return "The supplier changed since you loaded it. Reload and try again.";
  if (status === 428) return "Reload the supplier and try again.";
  if (status >= 500) return "The suppliers service is temporarily unavailable.";
  return "The supplier request could not be completed.";
}

async function request(path, { method = "GET", body, etag, signal } = {}) {
  const headers = { Accept: "application/json" };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  if (method !== "GET") headers["X-CSRF-TOKEN"] = await getCsrfToken();
  if (etag) headers["If-Match"] = etag;
  const response = await fetch(`${SUPPLIERS_PATH}${path}`, {
    method, credentials: "include", cache: "no-store", signal, headers,
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminSupplierApiError(messageFor(response.status, payload), response.status);
  return { data: payload, etag: response.headers.get("ETag") || payload?.etag || null };
}

function queryString(params) {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && value !== "") search.set(key, String(value));
  }
  const text = search.toString();
  return text ? `?${text}` : "";
}

export async function listSuppliers({ search, active, sort, page, pageSize, signal } = {}) {
  const { data } = await request(queryString({ search, active, sort, page, pageSize }), { signal });
  return data || { items: [], page: 1, pageSize: 24, total: 0, totalPages: 0 };
}

export async function getSupplier(id, { signal } = {}) {
  const { data, etag } = await request(`/${encodeURIComponent(id)}`, { signal });
  return { supplier: data, etag: etag || data?.etag || null };
}

export async function createSupplier(input) {
  const { data, etag } = await request("", { method: "POST", body: input });
  return { supplier: data, etag: etag || data?.etag || null };
}

export async function updateSupplier(id, input, etag) {
  const { data, etag: nextEtag } = await request(`/${encodeURIComponent(id)}`, { method: "PUT", body: input, etag });
  return { supplier: data, etag: nextEtag || data?.etag || null };
}

export async function disableSupplier(id, reason, etag) {
  const { data, etag: nextEtag } = await request(`/${encodeURIComponent(id)}/disable`, { method: "POST", body: { reason }, etag });
  return { supplier: data, etag: nextEtag || data?.etag || null };
}

export async function enableSupplier(id, reason, etag) {
  const { data, etag: nextEtag } = await request(`/${encodeURIComponent(id)}/enable`, { method: "POST", body: { reason }, etag });
  return { supplier: data, etag: nextEtag || data?.etag || null };
}

export async function listSupplierContacts(id, { signal } = {}) {
  const { data } = await request(`/${encodeURIComponent(id)}/contacts`, { signal });
  return Array.isArray(data) ? data : [];
}

export async function createSupplierContact(id, input) {
  const { data } = await request(`/${encodeURIComponent(id)}/contacts`, { method: "POST", body: input });
  return data;
}

export async function updateSupplierContact(id, contactId, input) {
  const { data } = await request(`/${encodeURIComponent(id)}/contacts/${encodeURIComponent(contactId)}`, { method: "PUT", body: input });
  return data;
}

export async function deleteSupplierContact(id, contactId) {
  await request(`/${encodeURIComponent(id)}/contacts/${encodeURIComponent(contactId)}`, { method: "DELETE" });
}

export async function listSupplierAddresses(id, { signal } = {}) {
  const { data } = await request(`/${encodeURIComponent(id)}/addresses`, { signal });
  return Array.isArray(data) ? data : [];
}

export async function createSupplierAddress(id, input) {
  const { data } = await request(`/${encodeURIComponent(id)}/addresses`, { method: "POST", body: input });
  return data;
}

export async function updateSupplierAddress(id, addressId, input) {
  const { data } = await request(`/${encodeURIComponent(id)}/addresses/${encodeURIComponent(addressId)}`, { method: "PUT", body: input });
  return data;
}

export async function deleteSupplierAddress(id, addressId) {
  await request(`/${encodeURIComponent(id)}/addresses/${encodeURIComponent(addressId)}`, { method: "DELETE" });
}
