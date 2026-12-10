import { safeLocalStorageGetItem, safeLocalStorageSetItem } from "../../storageSafety";

const ADMIN_STORE_SETTINGS_KEY = "kemra-admin-demo-store-settings";

export function isValidSupportEmail(value) {
  if (typeof value !== "string" || !value) return false;
  // Match the backend limits exactly: at most 256 characters, no separators or whitespace.
  if (value.length > 256) return false;
  // Reject injection/control separators and every whitespace character; check raw input, not trimmed input.
  if (/[\s?&#/\\]/.test(value)) return false;
  return /^[^@]+@[^@]+\.[^@]+$/.test(value);
}

export function isWebUrl(value) {
  if (typeof value !== "string" || !value.trim()) return true;
  const trimmed = value.trim();
  if (trimmed.length > 2048) return false;
  try {
    const url = new URL(trimmed);
    return url.protocol === "https:" || url.protocol === "http:";
  } catch {
    return false;
  }
}

function sanitizeSocials(socials = {}) {
  const merged = { ...defaultStoreSettings.socials, ...(socials || {}) };
  return Object.fromEntries(Object.entries(merged).map(([key, value]) => [
    key,
    typeof value === "string" && isWebUrl(value) ? value.trim() : "",
  ]));
}

export const defaultStoreSettings = {
  supportEmail: "support@kemra.com",
  footerDescription: "Perfume, sneakers, and watches with an ancient soul and a modern spirit.",
  lowStockThreshold: 4,
  socials: {
    instagram: "https://www.instagram.com/kemra_perfumes/",
    facebook: "https://www.facebook.com/share/18zhs9SmXH/",
    whatsapp: "https://wa.me/201141613775",
    tiktok: "https://www.tiktok.com/@kemra.perfumes",
  },
};

export function getAdminStoreSettings() {
  try {
    const saved = safeLocalStorageGetItem(ADMIN_STORE_SETTINGS_KEY);
    if (!saved) return defaultStoreSettings;
    const parsed = JSON.parse(saved);
    if (!parsed || typeof parsed !== "object") return defaultStoreSettings;
    const savedSupportEmail = typeof parsed.supportEmail === "string" ? parsed.supportEmail : null;
    return {
      ...defaultStoreSettings,
      ...parsed,
      supportEmail: savedSupportEmail == null
        ? defaultStoreSettings.supportEmail
        : isValidSupportEmail(savedSupportEmail) ? savedSupportEmail : "",
      lowStockThreshold: Number.isInteger(Number(parsed.lowStockThreshold)) && Number(parsed.lowStockThreshold) >= 1
        ? Number(parsed.lowStockThreshold)
        : defaultStoreSettings.lowStockThreshold,
      socials: sanitizeSocials(parsed.socials || {}),
    };
  } catch {
    return defaultStoreSettings;
  }
}

export function saveAdminStoreSettings(settings) {
  const result = safeLocalStorageSetItem(ADMIN_STORE_SETTINGS_KEY, JSON.stringify(settings));
  if (result.ok) return true;
  if (result.quotaExceeded) throw new Error(result.message);
  return false;
}
