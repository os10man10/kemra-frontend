// Admin customer master data (Batch 1). Real backend only: CSRF + credentials
// on every call, If-Match/ETag on versioned mutations, no localStorage substitute.
import { getCsrfToken } from "./auth";

const CUSTOMERS_PATH = "/api/v1/admin/customers";

export class AdminCustomerApiError extends Error {
  constructor(message, status) { super(message); this.name = "AdminCustomerApiError"; this.status = status; }
}

async function readJson(response) {
  const text = await response.text();
  if (!text) return null;
  try { return JSON.parse(text); } catch { return null; }
}

function messageFor(status, payload) {
  const firstError = payload?.errors && Object.values(payload.errors).flat().find((m) => typeof m === "string");
  if (firstError) return firstError;
  if (status === 400) return "The customer request is invalid. Check the highlighted values.";
  if (status === 401) return "Your admin session has expired. Sign in again.";
  if (status === 403) return "This account does not have permission to manage customers.";
  if (status === 404) return "The customer could not be found.";
  if (status === 409) return "This conflicts with the current customer data. Reload and try again.";
  if (status === 412) return "The customer changed since you loaded it. Reload and try again.";
  if (status === 428) return "Reload the customer and try again.";
  if (status === 429) return "Too many verification requests. Wait a minute and try again.";
  if (status >= 500) return "The customers service is temporarily unavailable.";
  return "The customer request could not be completed.";
}

async function request(path, { method = "GET", body, etag, signal } = {}) {
  const headers = { Accept: "application/json" };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  if (method !== "GET") headers["X-CSRF-TOKEN"] = await getCsrfToken();
  if (etag) headers["If-Match"] = etag;
  const response = await fetch(`${CUSTOMERS_PATH}${path}`, {
    method, credentials: "include", cache: "no-store", signal, headers,
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminCustomerApiError(messageFor(response.status, payload), response.status);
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

export async function listCustomers({ search, status, sort, page, pageSize, signal } = {}) {
  const { data } = await request(queryString({ search, status, sort, page, pageSize }), { signal });
  return data || { items: [], page: 1, pageSize: 24, total: 0, totalPages: 0 };
}

export async function getCustomer(id, { signal } = {}) {
  const { data, etag } = await request(`/${encodeURIComponent(id)}`, { signal });
  return { customer: data, etag: etag || data?.etag || null };
}

export async function createCustomer(input) {
  const { data, etag } = await request("", { method: "POST", body: input });
  return { customer: data, etag: etag || data?.etag || null };
}

export async function updateCustomer(id, input, etag) {
  const { data, etag: nextEtag } = await request(`/${encodeURIComponent(id)}`, { method: "PUT", body: input, etag });
  return { customer: data, etag: nextEtag || data?.etag || null };
}

export async function disableCustomer(id, reason, etag) {
  const { data, etag: nextEtag } = await request(`/${encodeURIComponent(id)}/disable`, { method: "POST", body: { reason }, etag });
  return { customer: data, etag: nextEtag || data?.etag || null };
}

export async function enableCustomer(id, reason, etag) {
  const { data, etag: nextEtag } = await request(`/${encodeURIComponent(id)}/enable`, { method: "POST", body: { reason }, etag });
  return { customer: data, etag: nextEtag || data?.etag || null };
}

export async function listCustomerContacts(id, { signal } = {}) {
  const { data } = await request(`/${encodeURIComponent(id)}/contacts`, { signal });
  return Array.isArray(data) ? data : [];
}

export async function createCustomerContact(id, input) {
  const { data, etag } = await request(`/${encodeURIComponent(id)}/contacts`, { method: "POST", body: input });
  return { contact: data, etag: etag || data?.etag || null };
}

export async function updateCustomerContact(id, contactId, input, etag) {
  const { data, etag: nextEtag } = await request(`/${encodeURIComponent(id)}/contacts/${encodeURIComponent(contactId)}`, { method: "PUT", body: input, etag });
  return { contact: data, etag: nextEtag || data?.etag || null };
}

export async function revokeCustomerContact(id, contactId, reason, etag) {
  const { data, etag: nextEtag } = await request(`/${encodeURIComponent(id)}/contacts/${encodeURIComponent(contactId)}/revoke`, { method: "POST", body: { reason }, etag });
  return { contact: data, etag: nextEtag || data?.etag || null };
}

export async function issueContactChallenge(id, contactId, reason) {
  const { data } = await request(`/${encodeURIComponent(id)}/contacts/${encodeURIComponent(contactId)}/challenges`, { method: "POST", body: { reason } });
  return data;
}

export async function completeContactChallenge(id, contactId, input) {
  const { data, etag } = await request(`/${encodeURIComponent(id)}/contacts/${encodeURIComponent(contactId)}/challenges/complete`, { method: "POST", body: input });
  return { contact: data, etag: etag || data?.etag || null };
}

export async function listCustomerAddresses(id, { signal } = {}) {
  const { data } = await request(`/${encodeURIComponent(id)}/addresses`, { signal });
  return Array.isArray(data) ? data : [];
}

export async function createCustomerAddress(id, input) {
  const { data, etag } = await request(`/${encodeURIComponent(id)}/addresses`, { method: "POST", body: input });
  return { address: data, etag: etag || data?.etag || null };
}

export async function updateCustomerAddress(id, addressId, input, etag) {
  const { data, etag: nextEtag } = await request(`/${encodeURIComponent(id)}/addresses/${encodeURIComponent(addressId)}`, { method: "PUT", body: input, etag });
  return { address: data, etag: nextEtag || data?.etag || null };
}

export async function deleteCustomerAddress(id, addressId, etag) {
  await request(`/${encodeURIComponent(id)}/addresses/${encodeURIComponent(addressId)}`, { method: "DELETE", etag });
}

export async function listCustomerOrders(id, { page, pageSize, signal } = {}) {
  const { data } = await request(`/${encodeURIComponent(id)}/orders${queryString({ page, pageSize })}`, { signal });
  return data || { items: [], page: 1, pageSize: 24, total: 0, totalPages: 0 };
}

export async function listCustomerLinkSuggestions(id, { signal } = {}) {
  const { data } = await request(`/${encodeURIComponent(id)}/link-suggestions`, { signal });
  return Array.isArray(data) ? data : [];
}
