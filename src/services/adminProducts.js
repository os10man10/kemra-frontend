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

export async function listAdminProducts({ signal } = {}) {
  const { payload } = await adminFetch("/products", { signal });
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

export async function archiveAdminProduct(id, etag) {
  return mutate(`/products/${encodeURIComponent(id)}`, "PATCH", {
    publicationStatus: "archived",
  }, { etag });
}
