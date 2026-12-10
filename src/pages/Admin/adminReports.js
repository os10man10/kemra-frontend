const cancelled = (order) => order.orderStatus === "Cancelled";
const amount = (value) => Number.isFinite(Number(value)) ? Number(value) : 0;
const text = (value) => typeof value === "string" ? value.trim() : "";

export function customerKey(customer = {}) {
  const email = text(customer.email).toLowerCase();
  const phone = text(customer.phone);
  const name = text(customer.name).toLowerCase();
  return email || phone || name || "unknown-customer";
}

export function customerReport(orders = []) {
  const customers = new Map();
  for (const order of orders) {
    const key = customerKey(order.customer);
    const current = customers.get(key) || {
      key,
      name: order.customer?.name || order.customer?.email || order.customer?.phone || "Unknown customer",
      email: order.customer?.email || "",
      phone: order.customer?.phone || "",
      orders: 0,
      orderCount: 0,
      spent: 0,
      latest: "",
      firstOrderAt: "",
      segment: "New",
    };
    const createdAt = order.createdAt || "";
    current.orders += 1;
    current.orderCount += 1;
    current.spent += cancelled(order) ? 0 : amount(order.total);
    if (createdAt) {
      current.latest = current.latest && current.latest > createdAt ? current.latest : createdAt;
      current.firstOrderAt = current.firstOrderAt && current.firstOrderAt < createdAt ? current.firstOrderAt : createdAt;
    }
    current.segment = current.orders > 1 ? "Returning" : "New";
    customers.set(key, current);
  }

  const items = [...customers.values()].sort((left, right) => String(right.latest).localeCompare(String(left.latest)));
  const returning = items.filter((customer) => customer.orders > 1).length;
  return {
    customers: items,
    totalCustomers: items.length,
    returningCustomers: returning,
    returningRate: items.length ? (returning / items.length) * 100 : 0,
    averageLifetimeSpend: items.length ? items.reduce((total, customer) => total + customer.spent, 0) / items.length : 0,
  };
}

function localDay(date) {
  const value = new Date(date);
  if (Number.isNaN(value.getTime())) return "";
  const year = value.getFullYear();
  const month = String(value.getMonth() + 1).padStart(2, "0");
  const day = String(value.getDate()).padStart(2, "0");
  return `${year}-${month}-${day}`;
}

function lastSevenDays() {
  const today = new Date();
  today.setHours(0, 0, 0, 0);
  return Array.from({ length: 7 }, (_, index) => {
    const date = new Date(today);
    date.setDate(today.getDate() - 6 + index);
    return {
      key: localDay(date),
      day: date.toLocaleDateString(undefined, { weekday: "short" }),
      amount: 0,
    };
  });
}

export function analyticsReport(orders = []) {
  const activeOrders = orders.filter((order) => !cancelled(order));
  const dailySales = lastSevenDays();
  const daysByKey = new Map(dailySales.map((day) => [day.key, day]));
  for (const order of activeOrders) {
    const key = localDay(order.createdAt);
    if (daysByKey.has(key)) daysByKey.get(key).amount += amount(order.total);
  }

  const customers = customerReport(orders);
  const products = new Map();
  for (const order of activeOrders) {
    for (const item of order.items || []) {
      const key = item.title || item.productId || "Unknown product";
      const current = products.get(key) || { name: key, units: 0, sales: 0 };
      current.units += amount(item.quantity);
      current.sales += amount(item.price) * amount(item.quantity);
      products.set(key, current);
    }
  }

  const subtotal = activeOrders.reduce((total, order) => total + amount(order.subtotal), 0);
  const discounts = activeOrders.reduce((total, order) => total + amount(order.discountAmount), 0);
  const shipping = activeOrders.reduce((total, order) => total + amount(order.shipping), 0);
  const tax = activeOrders.reduce((total, order) => total + amount(order.tax), 0);
  const grossSales = activeOrders.reduce((total, order) => total + amount(order.total), 0);
  return {
    orderCount: activeOrders.length,
    cancelledOrderCount: orders.length - activeOrders.length,
    grossSales,
    averageOrderValue: activeOrders.length ? grossSales / activeOrders.length : 0,
    returningCustomerRate: customers.returningRate,
    totalCustomers: customers.totalCustomers,
    dailySales,
    breakdown: { subtotal, discounts, shipping, tax, netSales: grossSales },
    topProducts: [...products.values()].sort((left, right) => right.units - left.units || right.sales - left.sales).slice(0, 10),
  };
}

export function shippingReport(orders = []) {
  const shipments = orders
    .filter((order) => !cancelled(order))
    .map((order) => ({
      orderId: order.id,
      order: order.id || order.databaseId || "Unknown order",
      customer: order.customer?.name || order.customer?.email || "Unknown customer",
      state: order.fulfillmentStatus || "Unfulfilled",
      updated: order.updatedAt || order.createdAt || "",
      paymentStatus: order.paymentStatus || "Pending",
      orderStatus: order.orderStatus || "New",
      etag: order.etag || "",
      source: order,
    }));
  return {
    shipments,
    unfulfilled: shipments.filter((shipment) => shipment.state === "Unfulfilled").length,
    preparing: shipments.filter((shipment) => shipment.state === "Preparing").length,
    shipped: shipments.filter((shipment) => shipment.state === "Shipped").length,
    delivered: shipments.filter((shipment) => shipment.state === "Delivered").length,
  };
}
