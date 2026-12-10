import { getCsrfToken } from "../../services/auth";
import { safeThumbnail } from "../../storageSafety";

// Payment states. Kept separate from fulfillment/shipping states.
export const paymentStatuses = ["Pending", "Paid"];
// Fulfillment/shipping states.
export const fulfillmentStatuses = ["Unfulfilled", "Preparing", "Shipped", "Delivered"];
export const orderStatuses = ["New", "Confirmed", "Cancelled"];

export class AdminOrdersApiError extends Error {
  constructor(message, status) {
    super(message);
    this.name = "AdminOrdersApiError";
    this.status = status;
  }
}

async function readJson(response) {
  try { return await response.json(); } catch { return null; }
}

function toUiOrder(order, responseEtag = null) {
  return {
    id: order.orderNumber,
    databaseId: order.id,
    etag: responseEtag || order.eTag || "",
    createdAt: order.createdAt,
    updatedAt: order.updatedAt,
    currencyCode: order.currencyCode,
    orderStatus: order.orderStatus,
    paymentStatus: order.paymentStatus,
    fulfillmentStatus: order.fulfillmentStatus,
    customer: {
      name: order.customer?.fullName || "Guest",
      email: order.customer?.email || "",
      phone: order.customer?.phone || "",
      address: order.customer?.addressLine1 || "",
      city: order.customer?.city || "",
      region: order.customer?.region || "",
    },
    items: (order.items || []).map((item) => ({
      cartKey: `${item.productId}:${item.variantId || ""}`,
      productId: item.productId,
      variantId: item.variantId,
      title: item.productName,
      // Server order snapshots are not rewritten into browser localStorage; render-time
      // images/thumbnails are included only when not base64 data URLs.
      thumbnail: safeThumbnail(item.imageUrl) ?? "",
      price: item.unitPrice,
      quantity: item.quantity,
      variants: item.options || {},
    })),
    subtotal: order.subtotal,
    discountCode: order.discountCode || "",
    discountAmount: order.discountAmount,
    shipping: order.shippingAmount,
    tax: order.taxAmount,
    total: order.totalAmount,
  };
}

export async function listAdminOrders({ signal } = {}) {
  const response = await fetch("/api/v1/admin/orders", { credentials: "include", cache: "no-store", signal, headers: { Accept: "application/json" } });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminOrdersApiError(payload?.detail || "Orders could not be loaded.", response.status);
  return Array.isArray(payload) ? payload.map((order) => toUiOrder(order)) : [];
}

export async function updateAdminOrder(order, changes) {
  const token = await getCsrfToken();
  const response = await fetch(`/api/v1/admin/orders/${encodeURIComponent(order.databaseId)}`, {
    method: "PATCH",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json", "Content-Type": "application/json", "X-CSRF-TOKEN": token, "If-Match": order.etag },
    body: JSON.stringify({ orderStatus: null, paymentStatus: null, fulfillmentStatus: null, reason: "Admin status update", note: null, ...changes }),
  });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminOrdersApiError(payload?.detail || "The order could not be updated.", response.status);
  return toUiOrder(payload, response.headers.get("ETag"));
}

export async function createCheckoutOrder({ customer, items, discountCode, paymentMethod, idempotencyKey }) {
  const token = await getCsrfToken();
  const response = await fetch("/api/v1/orders", {
    method: "POST",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json", "Content-Type": "application/json", "X-CSRF-TOKEN": token, "Idempotency-Key": idempotencyKey },
    body: JSON.stringify({
      customer: {
        fullName: customer.name,
        phone: customer.phone,
        email: customer.email,
        addressLine1: customer.address,
        city: customer.city,
        region: customer.region,
        country: "Egypt",
      },
      items: items.map((item) => ({ productId: item.productId, variantId: item.variantId ?? null, quantity: item.quantity })),
      discountCode,
      paymentMethod,
    }),
  });
  const payload = await readJson(response);
  if (!response.ok) throw new AdminOrdersApiError(payload?.detail || payload?.errors?.discountCode?.[0] || payload?.errors?.items?.[0] || "The order could not be placed. Check your cart and try again.", response.status);
  return toUiOrder(payload);
}
