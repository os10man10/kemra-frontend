// Admin departments (Category). Owner-only + CSRF. No mock data, no localStorage.
// Backend: /api/v1/admin/catalog/categories. Departments are NOT marketing collections.
import { getCsrfToken } from "./auth";

const CATEGORIES_PATH = "/api/v1/admin/catalog/categories";

export class AdminDepartmentApiError extends Error {
  constructor(message, status) {
    super(message);
    this.name = "AdminDepartmentApiError";
    this.status = status;
  }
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
  if (status === 403) return "This account cannot manage departments.";
  if (status === 404) return "The department no longer exists.";
  if (status === 409) return "This department is in use and cannot be deleted.";
  if (status === 503) return "The department service is temporarily unavailable.";
  return "The department request could not be completed.";
}

async function request(path, { method = "GET", body, csrf = true, signal } = {}) {
  const headers = { Accept: "application/json" };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  if (csrf && method !== "GET") headers["X-CSRF-TOKEN"] = await getCsrfToken();
  const response = await fetch(`${CATEGORIES_PATH}${path}`, {
    method,
    credentials: "include",
    cache: "no-store",
    signal,
    headers,
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminDepartmentApiError(messageFor(response.status, payload), response.status);
  return { payload, response };
}

export async function listAdminDepartments({ signal } = {}) {
  const { payload } = await request("", { signal, csrf: false });
  return Array.isArray(payload) ? payload : [];
}

// Swap one root department with its neighbouring root by exchanging their
// Position values. Identity is by id, never by index in the full flat list.
// Children (rows with a parentId) keep their slot, object and position and
// are never returned as changed. Returns null when there is no neighbour.
export function moveRoot(departments, id, direction) {
  const roots = departments.filter((d) => d.parentId == null);
  const rootIndex = roots.findIndex((d) => d.id === id);
  const targetIndex = rootIndex + direction;
  if (rootIndex < 0 || targetIndex < 0 || targetIndex >= roots.length) return null;
  const current = roots[rootIndex];
  const target = roots[targetIndex];
  // Distinct positions: exchange the two values (existing behaviour).
  // Tied positions: swapping equal values would be a no-op on the server,
  // so renumber roots only, in their new order, for stable distinct
  // positions. Roots whose numeric position does not change are left
  // untouched and excluded from `changed`.
  const newPositionById = new Map();
  if (current.position === target.position) {
    const reorderedRoots = [...roots];
    [reorderedRoots[rootIndex], reorderedRoots[targetIndex]] = [reorderedRoots[targetIndex], reorderedRoots[rootIndex]];
    reorderedRoots.forEach((root, i) => {
      if (root.position !== i) newPositionById.set(root.id, i);
    });
  } else {
    newPositionById.set(current.id, target.position);
    newPositionById.set(target.id, current.position);
  }
  const withSwappedPositions = departments.map((d) =>
    newPositionById.has(d.id) ? { ...d, position: newPositionById.get(d.id) } : d);
  // Reflect the new root order locally by exchanging the two roots' slots;
  // every other row (including children) keeps its slot and object.
  const currentSlot = withSwappedPositions.findIndex((d) => d.id === current.id);
  const targetSlot = withSwappedPositions.findIndex((d) => d.id === target.id);
  const next = [...withSwappedPositions];
  [next[currentSlot], next[targetSlot]] = [next[targetSlot], next[currentSlot]];
  return { departments: next, changed: next.filter((d) => newPositionById.has(d.id)) };
}

// Persist changed roots sequentially (the API has no atomic batch here).
// On failure, already-saved roots are compensated in reverse order by
// re-saving their original objects. This is best-effort only: it cannot
// guarantee atomicity. `saveOne(department)` performs one full update.
export async function saveChangedRoots(changed, originalsById, saveOne) {
  const saved = [];
  try {
    for (const d of changed) {
      await saveOne(d);
      saved.push(d);
    }
    return { ok: true };
  } catch (error) {
    let compensationFailed = false;
    for (const d of [...saved].reverse()) {
      const original = originalsById.get(d.id);
      if (!original) { compensationFailed = true; continue; }
      try { await saveOne(original); } catch { compensationFailed = true; }
    }
    return { ok: false, error, compensationFailed };
  }
}

export async function createAdminDepartment(department) {
  const { payload } = await request("", { method: "POST", body: department });
  return payload;
}

export async function updateAdminDepartment(id, department) {
  const { payload } = await request(`/${encodeURIComponent(id)}`, { method: "PUT", body: department });
  return payload;
}

export async function deleteAdminDepartment(id, { reassignProducts = false } = {}) {
  const query = reassignProducts ? "?reassignProducts=true" : "";
  await request(`/${encodeURIComponent(id)}${query}`, { method: "DELETE" });
  return true;
}
