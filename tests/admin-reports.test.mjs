import test from "node:test";
import assert from "node:assert/strict";
import { analyticsReport, customerReport, shippingReport } from "../src/pages/Admin/adminReports.js";

const now = new Date().toISOString();
const orders = [
  {
    id: "KMR-1",
    createdAt: now,
    updatedAt: now,
    orderStatus: "Confirmed",
    paymentStatus: "Pending",
    fulfillmentStatus: "Preparing",
    customer: { name: "A", email: "a@example.test", phone: "1" },
    total: 12,
    subtotal: 14,
    discountAmount: 2,
    shipping: 0,
    tax: 0,
    items: [{ title: "Kemra 50 ml", price: 7, quantity: 2 }],
  },
  {
    id: "KMR-2",
    createdAt: now,
    updatedAt: now,
    orderStatus: "Confirmed",
    paymentStatus: "Pending",
    fulfillmentStatus: "Shipped",
    customer: { name: "A", email: "a@example.test", phone: "1" },
    total: 8,
    subtotal: 8,
    discountAmount: 0,
    shipping: 0,
    tax: 0,
    items: [{ title: "Kemra 50 ml", price: 4, quantity: 2 }],
  },
  {
    id: "KMR-3",
    createdAt: now,
    updatedAt: now,
    orderStatus: "Cancelled",
    paymentStatus: "Pending",
    fulfillmentStatus: "Unfulfilled",
    customer: { name: "B", email: "b@example.test", phone: "" },
    total: 999,
    subtotal: 999,
    items: [],
  },
];

test("customer report uses real order snapshots and excludes cancelled value without dropping customers", () => {
  const report = customerReport(orders);
  assert.equal(report.totalCustomers, 2);
  assert.equal(report.returningCustomers, 1);
  const a = report.customers.find((customer) => customer.email === "a@example.test");
  assert.equal(a.orders, 2);
  assert.equal(a.spent, 20);
  assert.equal(a.segment, "Returning");
  assert.ok(report.customers.some((customer) => customer.name === "B"));
});

test("analytics uses actual active totals, breakdown, top products and last-seven-day totals", () => {
  const report = analyticsReport(orders);
  assert.equal(report.orderCount, 2);
  assert.equal(report.cancelledOrderCount, 1);
  assert.equal(report.grossSales, 20);
  assert.equal(report.averageOrderValue, 10);
  assert.deepEqual(report.breakdown, { subtotal: 22, discounts: 2, shipping: 0, tax: 0, netSales: 20 });
  assert.equal(report.topProducts[0].name, "Kemra 50 ml");
  assert.equal(report.topProducts[0].units, 4);
  assert.equal(report.topProducts[0].sales, 22);
  assert.equal(report.dailySales.length, 7);
  assert.equal(report.dailySales.at(-1).amount, 20);
});

test("shipping report maps actual fulfillment, never invents tracking or carrier", () => {
  const report = shippingReport(orders);
  assert.equal(report.shipments.length, 2); // cancelled excluded
  assert.equal(report.preparing, 1);
  assert.equal(report.shipped, 1);
  assert.equal(report.unfulfilled, 0);
  assert.ok(!("tracking" in report.shipments[0]));
  assert.ok(!("carrier" in report.shipments[0]));
});
