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

const serverDiscount = {
  id: 9,
  code: "SAVE10",
  discountType: "percentage",
  value: 10,
  minimumSubtotal: 0,
  startsAt: null,
  endsAt: null,
  isActive: true,
  maxUsageCount: 20,
  usageCount: 3,
};

test("admin discount service maps usage fields and always sends maxUsageCount", async () => {
  const { listAdminDiscounts, saveAdminDiscount } =
    await vite.ssrLoadModule("/src/pages/Admin/adminDiscounts.js");
  const originalFetch = globalThis.fetch;
  let putBody;
  let listPayload = [serverDiscount];

  try {
    globalThis.fetch = async (url, options = {}) => {
      if (String(url).endsWith("/api/v1/admin/auth/csrf")) {
        return response(200, { token: "csrf-token" });
      }
      if (options.method === "PUT" || options.method === "POST") {
        putBody = JSON.parse(options.body);
        return response(200, { ...serverDiscount, ...putBody, id: 9, usageCount: 3 });
      }
      return response(200, listPayload);
    };

    const [listed] = await listAdminDiscounts();
    assert.equal(listed.maxUsageCount, 20);
    assert.equal(listed.usageCount, 3);

    // The toggle/edit path spreads the mapped discount: the limit must survive.
    await saveAdminDiscount({ ...listed, active: false }, listed.id);
    assert.equal(putBody.maxUsageCount, 20);
    assert.equal(putBody.isActive, false);
    assert.ok(!("usageCount" in putBody), "usageCount must never be sent as a writable field");

    await saveAdminDiscount({ ...listed, maxUsageCount: "" }, listed.id);
    assert.equal(putBody.maxUsageCount, null);

    await saveAdminDiscount({ ...listed, maxUsageCount: null }, listed.id);
    assert.equal(putBody.maxUsageCount, null);

    await saveAdminDiscount({ ...listed, maxUsageCount: "7" }, listed.id);
    assert.equal(putBody.maxUsageCount, 7);

    listPayload = [{ ...serverDiscount, maxUsageCount: null, usageCount: 0 }];
    const [unlimited] = await listAdminDiscounts();
    assert.equal(unlimited.maxUsageCount, null);
    assert.equal(unlimited.usageCount, 0);
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("admin discounts page validates the maximum and displays usage read-only", async () => {
  const page = await readFile(new URL("../src/pages/Admin/AdminDiscountsPage.jsx", import.meta.url), "utf8");

  assert.match(page, /name="maxUsageCount"/);
  assert.match(page, /Maximum uses \(blank = unlimited\)/);
  assert.match(page, /Maximum uses must be a whole number of at least 1/);
  assert.match(page, /maxUsageCount: discount\.maxUsageCount == null \? "" : String\(discount\.maxUsageCount\)/);
  assert.match(page, /<th>Usage<\/th>/);
  assert.match(page, /discount\.usageCount \?\? 0/);
  assert.match(page, /discount\.maxUsageCount == null \? "Unlimited" : discount\.maxUsageCount/);
});
