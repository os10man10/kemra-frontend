export const QUOTA_EXCEEDED_MESSAGE =
  "Browser storage is full. Your change may not persist. Remove unused local data or free space, then try again.";
export const STORAGE_UNAVAILABLE_MESSAGE =
  "Browser storage could not save this change. It remains available for this session; check browser storage settings or try again.";

export function isQuotaExceededError(error) {
  return Boolean(
    error
    && (
      error.name === "QuotaExceededError"
      || error.name === "NS_ERROR_DOM_QUOTA_REACHED"
      || error.code === 22
      || error.code === 1014
    )
  );
}

export function safeThumbnail(value) {
  if (typeof value !== "string" || !value.trim()) return null;
  return value.trim().toLowerCase().startsWith("data:") ? null : value.trim();
}

export function safeLocalStorageSetItem(key, value) {
  try {
    window.localStorage.setItem(key, value);
    return { ok: true, error: null, message: null, quotaExceeded: false };
  } catch (error) {
    const quotaExceeded = isQuotaExceededError(error);
    return {
      ok: false,
      error,
      quotaExceeded,
      message: quotaExceeded ? QUOTA_EXCEEDED_MESSAGE : STORAGE_UNAVAILABLE_MESSAGE,
    };
  }
}

export function safeLocalStorageGetItem(key) {
  try {
    return window.localStorage.getItem(key);
  } catch {
    return null;
  }
}
