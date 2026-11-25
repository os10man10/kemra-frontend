const ADMIN_ORDERS_KEY = "kemra-demo-orders";

// Payment states. Kept separate from fulfillment/shipping states.
export const paymentStatuses = ["Pending", "Paid"];
// Fulfillment/shipping states.
export const fulfillmentStatuses = ["New", "Preparing", "Shipped", "Delivered", "Cancelled"];

function splitLegacyStatus(status) {
  // Legacy orders stored one combined `status`. Without evidence of payment,
  // a legacy order is kept as Pending on the payment dimension.
  const legacy = String(status || "New");
  return {
    paymentStatus: legacy === "Paid" ? "Paid" : "Pending",
    fulfillmentStatus: fulfillmentStatuses.includes(legacy) ? legacy : "New",
  };
}

function normalizeOrder(order) {
  if (!order || typeof order !== "object") return order;
  const legacy = splitLegacyStatus(order.status);
  return {
    ...order,
    paymentStatus: paymentStatuses.includes(order.paymentStatus) ? order.paymentStatus : legacy.paymentStatus,
    fulfillmentStatus: fulfillmentStatuses.includes(order.fulfillmentStatus) ? order.fulfillmentStatus : legacy.fulfillmentStatus,
  };
}

export function getAdminOrders() {
  try {
    const parsed = JSON.parse(window.localStorage.getItem(ADMIN_ORDERS_KEY) || "[]");
    return Array.isArray(parsed) ? parsed.filter((order) => order && typeof order === "object").map(normalizeOrder) : [];
  } catch {
    return [];
  }
}

function saveOrders(orders) {
  try {
    window.localStorage.setItem(ADMIN_ORDERS_KEY, JSON.stringify(orders));
    return true;
  } catch {
    return false;
  }
}

function updateAdminOrdersBy(orderId, changes) {
  const nextOrders = getAdminOrders().map((order) =>
    String(order.id) === String(orderId) ? { ...order, ...changes } : order
  );
  return saveOrders(nextOrders);
}

export function createAdminOrder(order) {
  const orderId = `KMR-${Date.now().toString(36).toUpperCase()}`;
  const createdOrder = {
    ...order,
    id: orderId,
    createdAt: new Date().toISOString(),
    paymentStatus: "Pending",
    fulfillmentStatus: "New",
  };
  return saveOrders([createdOrder, ...getAdminOrders()]) ? createdOrder : null;
}

export function updateAdminOrderPaymentStatus(orderId, paymentStatus) {
  if (!paymentStatuses.includes(paymentStatus)) return false;
  return updateAdminOrdersBy(orderId, { paymentStatus, updatedAt: new Date().toISOString() });
}

export function updateAdminOrderFulfillmentStatus(orderId, fulfillmentStatus) {
  if (!fulfillmentStatuses.includes(fulfillmentStatus)) return false;
  return updateAdminOrdersBy(orderId, { fulfillmentStatus, updatedAt: new Date().toISOString() });
}
