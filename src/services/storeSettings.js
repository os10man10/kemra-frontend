import { getCsrfToken } from "./auth";

const PUBLIC_STORE_SETTINGS_PATH = "/api/v1/store-settings";
const ADMIN_STORE_SETTINGS_PATH = "/api/v1/admin/store-settings";

export const emptyServerStoreSettings = {
  supportEmail: "",
  footerDescription: "",
  lowStockThreshold: 4,
  socials: {
    instagram: "",
    facebook: "",
    whatsapp: "",
    tiktok: "",
  },
};

async function readJson(response) {
  try { return await response.json(); } catch { return null; }
}

function normalizeSettings(payload) {
  return {
    supportEmail: typeof payload?.supportEmail === "string" ? payload.supportEmail : "",
    footerDescription: typeof payload?.footerDescription === "string" ? payload.footerDescription : "",
    lowStockThreshold: payload?.lowStockThreshold == null || !Number.isInteger(Number(payload.lowStockThreshold))
      ? 4
      : Number(payload.lowStockThreshold),
    socials: {
      instagram: payload?.socials?.instagram || "",
      facebook: payload?.socials?.facebook || "",
      whatsapp: payload?.socials?.whatsapp || "",
      tiktok: payload?.socials?.tiktok || "",
    },
  };
}

function validationMessage(payload) {
  if (payload?.errors && typeof payload.errors === "object") {
    const messages = Object.values(payload.errors)
      .flat()
      .filter((message) => typeof message === "string" && message.trim());
    if (messages.length) return [...new Set(messages)].join(" ");
  }
  return "";
}

function messageFor(status, payload, fallback) {
  const fieldMessage = validationMessage(payload);
  if (fieldMessage) return fieldMessage;
  return payload?.detail || payload?.title || (status === 401 ? "Your Owner session has expired. Sign in again." : status === 403 ? "This account cannot manage store settings." : status === 503 ? "Store settings are temporarily unavailable." : fallback);
}

async function request(path, { method = "GET", body } = {}) {
  const headers = { Accept: "application/json" };
  if (method !== "GET") {
    headers["Content-Type"] = "application/json";
    headers["X-CSRF-TOKEN"] = await getCsrfToken();
  }
  const response = await fetch(path, {
    method,
    credentials: "include",
    cache: "no-store",
    headers,
    ...(body === undefined ? {} : { body: JSON.stringify(body) }),
  });
  const payload = await readJson(response);
  if (!response.ok) {
    const error = new Error(messageFor(response.status, payload, "Store settings could not be loaded or saved."));
    error.status = response.status;
    error.fieldErrors = payload?.errors && typeof payload.errors === "object" ? payload.errors : null;
    throw error;
  }
  return payload;
}

export async function getPublicStoreSettings({ signal } = {}) {
  const response = await fetch(PUBLIC_STORE_SETTINGS_PATH, {
    credentials: "same-origin",
    cache: "no-store",
    headers: { Accept: "application/json" },
    ...(signal ? { signal } : {}),
  });
  const payload = await readJson(response);
  if (!response.ok) throw new Error(messageFor(response.status, payload, "Store settings are unavailable."));
  return normalizeSettings(payload);
}

export async function getServerStoreSettings() {
  return normalizeSettings(await request(ADMIN_STORE_SETTINGS_PATH));
}

export async function saveServerStoreSettings(settings) {
  const payload = {
    supportEmail: settings.supportEmail,
    footerDescription: settings.footerDescription,
    lowStockThreshold: Number(settings.lowStockThreshold),
    socials: {
      instagram: settings.socials?.instagram || "",
      facebook: settings.socials?.facebook || "",
      whatsapp: settings.socials?.whatsapp || "",
      tiktok: settings.socials?.tiktok || "",
    },
  };
  return normalizeSettings(await request(ADMIN_STORE_SETTINGS_PATH, { method: "PUT", body: payload }));
}
