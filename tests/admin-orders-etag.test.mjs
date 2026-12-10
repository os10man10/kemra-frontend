import test from "node:test";
import assert from "node:assert/strict";
import { createServer } from "vite";
import { tmpdir } from "node:os";
import { join } from "node:path";

const eTag = '"AAAAAAAAAAAAAAAA"';
let vite;

function response(status, payload, headers = new Headers()) {
  return {
    ok: status >= 200 && status < 300,
    status,
    headers,
    json: async () => payload,
    text: async () => JSON.stringify(payload),
  };
}

function orderPayload() {
  return {
    id: 41,
    orderNumber: "KMR-TEST-41",
    createdAt: "2026-12-08T00:00:00Z",
    updatedAt: "2026-12-08T00:00:00Z",
    orderStatus: "Confirmed",
    paymentStatus: "Pending",
    fulfillmentStatus: "Unfulfilled",
    subtotal: 10,
    totalAmount: 10,
    currencyCode: "EGP",
    customer: {},
    items: [],
    eTag,
  };
}

test.before(async () => {
  vite = await createServer({
    appType: "custom",
    logLevel: "silent",
    cacheDir: join(tmpdir(), "kemra-vite-test-cache"),
    server: { middlewareMode: true },
  });
});

test.after(async () => {
  await vite?.close();
});

test("AdminOrderDto eTag response value is preserved and If-Match uses the same value", async () => {
  const { listAdminOrders, updateAdminOrder } = await vite.ssrLoadModule("/src/pages/Admin/adminOrders.js");
  const originalFetch = globalThis.fetch;
  let patchHeaders;
  let patchBody;
  let patchUrl;
  let patchMethod;

  try {
    globalThis.fetch = async (url, options = {}) => {
      if (String(url).endsWith("/api/v1/admin/auth/csrf")) {
        return response(200, { token: "csrf-token" });
      }

      if (options.method === "PATCH") {
        patchUrl = url;
        patchMethod = options.method;
        patchHeaders = options.headers;
        patchBody = JSON.parse(options.body);
        return response(200, orderPayload(), new Headers({ ETag: eTag }));
      }

      return response(200, [orderPayload()]);
    };

    const [order] = await listAdminOrders();
    assert.equal(order.etag, eTag);
    assert.equal(order.id, "KMR-TEST-41");
    assert.equal(order.databaseId, 41);

    await updateAdminOrder(order, {
      fulfillmentStatus: "Preparing",
      reason: "Focused ETag test",
      note: null,
    });

    assert.equal(patchMethod, "PATCH");
    assert.equal(patchUrl, "/api/v1/admin/orders/41");
    assert.equal(patchHeaders["If-Match"], eTag);
    assert.equal(patchHeaders["X-CSRF-TOKEN"], "csrf-token");
    assert.equal(patchHeaders["Content-Type"], "application/json");
    assert.equal(patchHeaders.Accept, "application/json");
    assert.equal(orderPayload().eTag, eTag);
    assert.equal(patchBody.orderStatus, null);
    assert.equal(patchBody.paymentStatus, null);
    assert.equal(patchBody.fulfillmentStatus, "Preparing");
    assert.equal(patchBody.reason, "Focused ETag test");
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("Order-derived shipping preserves the order ETag for update operations", async () => {
  const { shippingReport } = await vite.ssrLoadModule("/src/pages/Admin/adminReports.js");
  const source = { ...orderPayload(), etag: eTag, createdAt: new Date().toISOString(), updatedAt: new Date().toISOString() };
  assert.equal(shippingReport([source]).shipments[0].etag, eTag);
});
