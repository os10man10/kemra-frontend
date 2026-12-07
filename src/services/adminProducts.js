import { getCsrfToken } from "./auth";

const ADMIN_CATALOG_PATH = "/api/v1/admin/catalog";

export class AdminProductApiError extends Error {
  constructor(message, status, fieldErrors = null) {
    super(message);
    this.name = "AdminProductApiError";
    this.status = status;
    this.fieldErrors = fieldErrors;
  }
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

function validationMessage(payload) {
  if (payload?.errors && typeof payload.errors === "object") {
    const messages = Object.values(payload.errors)
      .flat()
      .filter((message) => typeof message === "string" && message.trim());
    if (messages.length) return [...new Set(messages)].join(" ");
  }
  return payload?.detail || payload?.title || "";
}

function messageFor(status, payload) {
  const serverMessage = validationMessage(payload);
  if (serverMessage) return serverMessage;
  if (status === 401) return "Your Owner session has expired. Sign in again.";
  if (status === 403) return "This account cannot manage products.";
  if (status === 404) return "The product no longer exists.";
  if (status === 409) return "The product conflicts with another record. Reload and try again.";
  if (status === 412) return "The product changed in another session. Reload it and try again.";
  if (status === 428) return "The product version is missing. Reload it and try again.";
  if (status === 503) return "The product service is temporarily unavailable.";
  return "The product request could not be completed.";
}

async function adminFetch(path, { signal, ...options } = {}) {
  const response = await fetch(`${ADMIN_CATALOG_PATH}${path}`, {
    credentials: "include",
    cache: "no-store",
    signal,
    ...options,
    headers: {
      Accept: "application/json",
      ...(options.headers || {}),
    },
  });

  const payload = await readJson(response);
  if (!response.ok) {
    throw new AdminProductApiError(
      messageFor(response.status, payload),
      response.status,
      payload?.errors || null
    );
  }

  return { payload, response };
}

export async function listAdminProducts({ page = 1, pageSize = 25, search = "", status = "", signal } = {}) {
  const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
  if (search.trim()) query.set("search", search.trim());
  if (status) query.set("status", status);
  const { payload } = await adminFetch(`/products?${query.toString()}`, { signal });
  // Keep the UI usable while an already-running API process still serves the
  // legacy array response. The rebuilt API returns the paged contract below.
  if (Array.isArray(payload)) {
    const filtered = payload.filter((product) => {
      const matchesSearch = !search.trim() || [product.title, product.brand, product.categoryName]
        .some((value) => String(value || "").toLocaleLowerCase().includes(search.trim().toLocaleLowerCase()));
      return matchesSearch && (!status || product.publicationStatus === status);
    });
    const totalPages = Math.ceil(filtered.length / pageSize);
    const start = (page - 1) * pageSize;
    const statusCounts = payload.reduce((counts, product) => {
      if (Object.hasOwn(counts, product.publicationStatus)) counts[product.publicationStatus] += 1;
      return counts;
    }, { published: 0, draft: 0, archived: 0 });
    return { items: filtered.slice(start, start + pageSize), page, pageSize, total: filtered.length, totalPages, statusCounts };
  }
  return {
    items: Array.isArray(payload?.items) ? payload.items : [],
    page: Number(payload?.page) || page,
    pageSize: Number(payload?.pageSize) || pageSize,
    total: Number(payload?.total) || 0,
    totalPages: Number(payload?.totalPages) || 0,
    statusCounts: payload?.statusCounts || { published: 0, draft: 0, archived: 0 },
  };
}

export async function listAllAdminProducts({ pageSize = 50, signal } = {}) {
  const products = [];
  let page = 1;
  let totalPages = 1;

  while (page <= totalPages) {
    const result = await listAdminProducts({ page, pageSize, signal });
    products.push(...result.items);
    totalPages = result.totalPages;
    page += 1;
  }

  return products;
}

export async function adjustAdminInventory(changes) {
  const { payload } = await mutate("/inventory/adjustments", "PUT", { changes });
  return Array.isArray(payload) ? payload : [];
}

export async function listAdminInventoryMovements({ signal } = {}) {
  const { payload } = await adminFetch("/inventory/movements", { signal });
  return Array.isArray(payload) ? payload : [];
}

export async function getAdminProduct(id, { signal } = {}) {
  const { payload, response } = await adminFetch(`/products/${encodeURIComponent(id)}`, { signal });
  return {
    ...(payload || {}),
    etag: response.headers.get("ETag") || "",
  };
}

export async function listAdminCategories({ signal } = {}) {
  const { payload } = await adminFetch("/categories", { signal });
  return Array.isArray(payload) ? payload : [];
}

async function mutate(path, method, body, { etag } = {}) {
  const csrfToken = await getCsrfToken();
  const headers = {
    "Content-Type": "application/json",
    "X-CSRF-TOKEN": csrfToken,
  };
  if (etag) headers["If-Match"] = etag;

  const { payload, response } = await adminFetch(path, {
    method,
    headers,
    body: JSON.stringify(body),
  });

  return {
    payload,
    etag: response.headers.get("ETag") || "",
  };
}

export async function createAdminProduct(product) {
  return mutate("/products", "POST", product);
}

export async function updateAdminProduct(id, product, etag) {
  return mutate(`/products/${encodeURIComponent(id)}`, "PUT", product, { etag });
}

export async function updateAdminProductVariants(id, variants, etag) {
  return mutate(`/products/${encodeURIComponent(id)}/variants`, "PUT", { variants }, { etag });
}

export async function updateAdminProductStatus(id, publicationStatus, etag) {
  return mutate(`/products/${encodeURIComponent(id)}`, "PATCH", { publicationStatus }, { etag });
}

export async function archiveAdminProduct(id, etag) {
  return mutate(`/products/${encodeURIComponent(id)}`, "PATCH", {
    publicationStatus: "archived",
  }, { etag });
}
