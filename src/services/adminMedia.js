// Admin Media Library client. Owner-only + CSRF. No mock data, no localStorage.
// Backend: GET/POST /api/v1/admin/media, GET/PUT/DELETE /api/v1/admin/media/{id}.
import { getCsrfToken } from "./auth";

const MEDIA_PATH = "/api/v1/admin/media";

export class AdminMediaApiError extends Error {
  constructor(message, status) {
    super(message);
    this.name = "AdminMediaApiError";
    this.status = status;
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

function messageFor(status) {
  // Never echo free-form server detail/title text to the UI; status-mapped messages only.
  if (status === 401) return "Your Owner session has expired. Sign in again.";
  if (status === 403) return "This account cannot manage media.";
  if (status === 404) return "The media item no longer exists.";
  if (status === 409) return "This media asset is used and cannot be deleted.";
  if (status === 503) return "The media service is temporarily unavailable.";
  return "The media request could not be completed.";
}

export async function listAdminMedia({ search = "", kind, page = 1, pageSize = 24, signal } = {}) {
  const params = new URLSearchParams();
  if (search.trim()) params.set("search", search.trim());
  // Optional kind filter ("Image" | "Video" | "All"). Omitting it keeps the backend
  // default ("Image"), so existing Products/Collections callers are unchanged.
  if (typeof kind === "string" && kind.trim()) params.set("kind", kind.trim());
  params.set("page", String(page));
  params.set("pageSize", String(pageSize));
  const response = await fetch(`${MEDIA_PATH}?${params.toString()}`, {
    credentials: "include",
    cache: "no-store",
    signal,
    headers: { Accept: "application/json" },
  });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminMediaApiError(messageFor(response.status, payload), response.status);
  return payload || { items: [], page: 1, pageSize, total: 0, totalPages: 0 };
}

export async function uploadAdminMedia(file, { altText = "" } = {}) {
  if (!(file instanceof Blob)) throw new AdminMediaApiError("Choose a media file to upload.", 400);
  const form = new FormData();
  form.append("file", file, file.name || "upload");
  if (altText.trim()) form.append("altText", altText.trim());

  const csrfToken = await getCsrfToken();
  const response = await fetch(MEDIA_PATH, {
    method: "POST",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json", "X-CSRF-TOKEN": csrfToken },
    body: form,
  });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminMediaApiError(messageFor(response.status, payload), response.status);
  return payload;
}

export async function updateAdminMediaAltText(id, altText) {
  const csrfToken = await getCsrfToken();
  const response = await fetch(`${MEDIA_PATH}/${encodeURIComponent(id)}`, {
    method: "PUT",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json", "Content-Type": "application/json", "X-CSRF-TOKEN": csrfToken },
    body: JSON.stringify({ altText: altText ?? "" }),
  });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminMediaApiError(messageFor(response.status, payload), response.status);
  return payload;
}

export async function deleteAdminMedia(id) {
  const csrfToken = await getCsrfToken();
  const response = await fetch(`${MEDIA_PATH}/${encodeURIComponent(id)}`, {
    method: "DELETE",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json", "X-CSRF-TOKEN": csrfToken },
  });
  if (response.status === 204) return true;
  const payload = await readJson(response);
  if (!response.ok) throw new AdminMediaApiError(messageFor(response.status, payload), response.status);
  return true;
}
