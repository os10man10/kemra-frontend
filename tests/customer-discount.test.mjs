import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { createServer } from "vite";
import { tmpdir } from "node:os";
import { join } from "node:path";

let vite;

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

function response(status, payload) {
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: new Headers(),
    json: async () => payload,
    text: async () => JSON.stringify(payload),
  };
}

const LIMIT_MESSAGE = "This discount code has reached its usage limit.";

test("customer discount validation surfaces the backend usage-limit message verbatim", async () => {
  const { validateDiscountCode } = await vite.ssrLoadModule("/src/pages/Admin/adminDiscounts.js");
  const originalFetch = globalThis.fetch;
  let payload;

  try {
    globalThis.fetch = async () => response(200, payload);

    payload = { valid: true, message: "SAVE10 applied successfully.", discountAmount: 10 };
    const valid = await validateDiscountCode("save10", 100);
    assert.equal(valid.valid, true);
    assert.equal(valid.discountAmount, 10);

    payload = { valid: false, message: LIMIT_MESSAGE, discountAmount: 0 };
    const limited = await validateDiscountCode("SAVE10", 100);
    assert.equal(limited.valid, false);
    assert.equal(limited.message, LIMIT_MESSAGE);
    assert.equal(limited.discountAmount, 0);
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("checkout usage-limit rejection surfaces discountCode error once with no success or retry", async () => {
  const { createCheckoutOrder } = await vite.ssrLoadModule("/src/pages/Admin/adminOrders.js");
  const originalFetch = globalThis.fetch;
  let orderPosts = 0;
  let idempotencyKey;

  try {
    globalThis.fetch = async (url, options = {}) => {
      if (String(url).endsWith("/api/v1/admin/auth/csrf")) {
        return response(200, { token: "csrf-token" });
      }
      orderPosts += 1;
      idempotencyKey = options.headers["Idempotency-Key"];
      return response(400, {
        title: "One or more validation errors occurred.",
        errors: { discountCode: [LIMIT_MESSAGE] },
      });
    };

    await assert.rejects(
      createCheckoutOrder({
        customer: { name: "Test", phone: "0100", email: "a@b.co", address: "1 St", city: "Cairo", region: "Cairo" },
        items: [{ productId: 9, variantId: null, quantity: 1 }],
        discountCode: "SAVE10",
        paymentMethod: "cash-on-delivery",
        idempotencyKey: "customer-discount-test-key",
      }),
      (error) => {
        assert.equal(error.message, LIMIT_MESSAGE);
        assert.equal(error.status, 400);
        return true;
      },
    );
    assert.equal(orderPosts, 1, "service must not retry automatically");
    assert.equal(idempotencyKey, "customer-discount-test-key");
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("discount field clears stale cart errors on edit and checkout shows rejection without success state", async () => {
  const field = await readFile(new URL("../src/components/DiscountCodeField.jsx", import.meta.url), "utf8");
  const checkout = await readFile(new URL("../src/pages/CheckoutPage.jsx", import.meta.url), "utf8");

  // Cart-level errors only render while the typed input still matches the applied
  // code; editing the input clears local feedback immediately.
  assert.match(field, /inputMatchesApplied/);
  assert.match(field, /code\.trim\(\)\.toUpperCase\(\) === discountCode/);
  assert.match(field, /setFeedback\(""\)/);

  const catchStart = checkout.indexOf("} catch (error) {");
  const finallyStart = checkout.indexOf("} finally {", catchStart);
  assert.ok(catchStart >= 0 && finallyStart > catchStart);
  const catchSegment = checkout.slice(catchStart, finallyStart);
  assert.match(catchSegment, /setSubmitError\(error\.message/);
  assert.ok(!catchSegment.includes("setDemoOrder"), "rejection must not enter the success confirmation");
  assert.ok(!catchSegment.includes("clearCart"), "rejection must keep the cart for a corrected manual retry");

  const submitStart = checkout.indexOf("const handleSubmit = async");
  const submitEnd = checkout.indexOf("setDemoOrder(order);", submitStart);
  const submitSegment = checkout.slice(submitStart, submitEnd);
  assert.equal(submitSegment.split("createCheckoutOrder(").length - 1, 1, "checkout submits exactly once per user action");
  assert.match(submitSegment, /if \(!idempotencyKey\.current\)/);
});
