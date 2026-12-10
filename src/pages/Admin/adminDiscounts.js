import { getCsrfToken } from "../../services/auth";

const DISCOUNTS_PATH = "/api/v1/admin/discounts";

export function normalizeDiscountCode(code) {
  return String(code || "").trim().toUpperCase();
}

function mapDiscount(discount) {
  return {
    id: discount.id,
    code: discount.code,
    type: discount.discountType,
    value: discount.value,
    minimumSubtotal: discount.minimumSubtotal,
    startsAt: discount.startsAt || "",
    endsAt: discount.endsAt || "",
    active: Boolean(discount.isActive),
    maxUsageCount: discount.maxUsageCount ?? null,
    usageCount: discount.usageCount ?? 0,
  };
}

async function readJson(response) {
  try { return await response.json(); } catch { return null; }
}

function errorFrom(response, payload) {
  const detail = payload?.detail || payload?.title || Object.values(payload?.errors || {}).flat().find(Boolean);
  if (detail) return detail;
  if (response.status === 401) return "Your Owner session has expired. Sign in again.";
  if (response.status === 403) return "This account cannot manage discounts.";
  if (response.status === 409) return "That discount code already exists.";
  return "The discount request could not be completed.";
}

export async function listAdminDiscounts({ signal } = {}) {
  const response = await fetch(DISCOUNTS_PATH, { credentials: "include", cache: "no-store", signal, headers: { Accept: "application/json" } });
  const payload = await readJson(response);
  if (!response.ok) throw new Error(errorFrom(response, payload));
  return Array.isArray(payload) ? payload.map(mapDiscount) : [];
}

export async function saveAdminDiscount(discount, id = null) {
  const csrfToken = await getCsrfToken();
  const response = await fetch(id == null ? DISCOUNTS_PATH : `${DISCOUNTS_PATH}/${encodeURIComponent(id)}`, {
    method: id == null ? "POST" : "PUT",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json", "Content-Type": "application/json", "X-CSRF-TOKEN": csrfToken },
    body: JSON.stringify({
      code: normalizeDiscountCode(discount.code),
      discountType: discount.type,
      value: Number(discount.value),
      minimumSubtotal: Number(discount.minimumSubtotal) || 0,
      startsAt: discount.startsAt || null,
      endsAt: discount.endsAt || null,
      isActive: Boolean(discount.active),
      maxUsageCount: discount.maxUsageCount === "" || discount.maxUsageCount == null ? null : Number(discount.maxUsageCount),
    }),
  });
  const payload = await readJson(response);
  if (!response.ok) throw new Error(errorFrom(response, payload));
  return mapDiscount(payload);
}

export async function validateDiscountCode(code, subtotal) {
  const params = new URLSearchParams({ code: normalizeDiscountCode(code), subtotal: String(Math.max(0, Number(subtotal) || 0)) });
  const response = await fetch(`/api/v1/discounts/validate?${params.toString()}`, { cache: "no-store", headers: { Accept: "application/json" } });
  const payload = await readJson(response);
  if (!response.ok) throw new Error(errorFrom(response, payload));
  return payload;
}
