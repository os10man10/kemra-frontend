// Admin + Public Banners API client (Phase 2E-3).
// Admin: Owner-only + CSRF under /api/v1/admin/banners.
// Public: unauthenticated GET /api/v1/catalog/banners (visible, in-window only),
// resolved against the same API origin as the storefront catalog.
import { getCsrfToken } from "./auth";
import { resolveProductsApiBaseUrl } from "./productsApiBaseUrl";

const ADMIN_BANNERS_PATH = "/api/v1/admin/banners";
const PUBLIC_BANNERS_PATH = "/api/v1/catalog/banners";

// Mirror the storefront catalog base-url resolution (Vite proxy in dev,
// VITE_API_BASE_URL origin in production). Import.meta.env is undefined under node tests.
const __env = typeof import.meta !== "undefined" ? import.meta.env ?? {} : {};
const API_BASE_URL = resolveProductsApiBaseUrl(__env.VITE_API_BASE_URL, { prod: __env.PROD === true });

export class AdminBannersApiError extends Error {
  constructor(message, status) {
    super(message);
    this.name = "AdminBannersApiError";
    this.status = status;
  }
}

/** Resolve a backend media/catalog-relative URL against the API origin; absolute URLs pass through. */
export function resolveBannerMediaUrl(url) {
  if (!url || typeof url !== "string") return null;
  if (/^https?:\/\//i.test(url) || url.startsWith("data:") || url.startsWith("blob:")) return url;
  if (url.startsWith("/api/v1/") || url.startsWith("/api/")) return `${API_BASE_URL}${url}`;
  return url;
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

function messageFor(status) {
  // Never echo free-form server detail/title text to the UI; status-mapped messages only.
  if (status === 401) return "Your Owner session has expired. Sign in again.";
  if (status === 403) return "This account cannot manage banners.";
  if (status === 404) return "The banner no longer exists.";
  if (status === 409) return "The banner was changed. Reload and retry.";
  if (status === 503) return "The banner service is temporarily unavailable.";
  return "The banner request could not be completed.";
}

function ensureOk(response, payload) {
  if (!response.ok) throw new AdminBannersApiError(messageFor(response.status, payload), response.status);
}

export async function listAdminBanners({ search = "", page = 1, pageSize = 100, signal } = {}) {
  const params = new URLSearchParams();
  if (search.trim()) params.set("search", search.trim());
  params.set("page", String(page));
  params.set("pageSize", String(pageSize));
  const response = await fetch(`${ADMIN_BANNERS_PATH}?${params.toString()}`, {
    credentials: "include",
    cache: "no-store",
    signal,
    headers: { Accept: "application/json" },
  });
  const payload = await readJson(response);
  ensureOk(response, payload);
  return payload || { items: [], page: 1, pageSize, total: 0, totalPages: 0 };
}

async function saveAdminBanner(method, path, bannerPayload) {
  const csrfToken = await getCsrfToken();
  const response = await fetch(path, {
    method,
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json", "Content-Type": "application/json", "X-CSRF-TOKEN": csrfToken },
    body: JSON.stringify(bannerPayload),
  });
  const payload = await readJson(response);
  ensureOk(response, payload);
  return payload;
}

export function createAdminBanner(bannerPayload) {
  return saveAdminBanner("POST", ADMIN_BANNERS_PATH, bannerPayload);
}

export function updateAdminBanner(id, bannerPayload) {
  return saveAdminBanner("PUT", `${ADMIN_BANNERS_PATH}/${encodeURIComponent(id)}`, bannerPayload);
}

export async function deleteAdminBanner(id) {
  const csrfToken = await getCsrfToken();
  const response = await fetch(`${ADMIN_BANNERS_PATH}/${encodeURIComponent(id)}`, {
    method: "DELETE",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json", "X-CSRF-TOKEN": csrfToken },
  });
  if (response.status === 204) return true;
  const payload = await readJson(response);
  ensureOk(response, payload);
  return true;
}

/** Public catalog destination options for the banner destination pickers. */
export async function listBannerDestinations({ signal } = {}) {
  const headers = { Accept: "application/json" };
  const [categoriesResponse, collectionsResponse] = await Promise.all([
    fetch(`${API_BASE_URL}/api/v1/catalog/categories`, { credentials: "same-origin", cache: "no-store", signal, headers }),
    fetch(`${API_BASE_URL}/api/v1/catalog/collections`, { credentials: "same-origin", cache: "no-store", signal, headers }),
  ]);
  const categoriesPayload = await readJson(categoriesResponse);
  ensureOk(categoriesResponse, categoriesPayload);
  const collectionsPayload = await readJson(collectionsResponse);
  ensureOk(collectionsResponse, collectionsPayload);
  const toOption = (item) => ({ id: item.id, slug: item.slug, name: item.name });
  return {
    categories: Array.isArray(categoriesPayload) ? categoriesPayload.map(toOption) : [],
    collections: Array.isArray(collectionsPayload) ? collectionsPayload.map(toOption) : [],
  };
}

/** Public storefront banners: visible and inside their schedule window, in display order. */
export async function listPublicBanners({ signal } = {}) {
  const response = await fetch(`${API_BASE_URL}${PUBLIC_BANNERS_PATH}`, {
    credentials: "same-origin",
    cache: "no-store",
    signal,
    headers: { Accept: "application/json" },
  });
  const payload = await readJson(response);
  ensureOk(response, payload);
  return Array.isArray(payload) ? payload : [];
}
