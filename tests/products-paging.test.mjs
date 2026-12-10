import test from "node:test";
import assert from "node:assert/strict";
import { getProducts, getProductsByCategory, searchProducts } from "../src/services/products.js";

// Fake catalog server honouring the real backend paging contract:
// page defaults to 1, pageSize defaults to 20 and is clamped to 50,
// and every response carries Items/Page/PageSize/Total/TotalPages.
function installFakeCatalog(totalItems, { onFirstPage } = {}) {
  const calls = [];
  const items = Array.from({ length: totalItems }, (_, i) => ({
    Id: i + 1,
    Title: `P${i + 1}`,
    Brand: null,
    CategorySlug: "perfumes",
    Price: { Min: 1, Max: 1 },
    ImageUrl: null,
  }));
  const originalFetch = globalThis.fetch;
  globalThis.fetch = async (url, init) => {
    calls.push(String(url));
    if (init?.signal?.aborted) {
      const error = new Error("The operation was aborted.");
      error.name = "AbortError";
      throw error;
    }
    const parsed = new URL(String(url), "http://test.local");
    const page = Number(parsed.searchParams.get("page") ?? 1);
    const requestedSize = parsed.searchParams.get("pageSize");
    const size = requestedSize ? Math.min(Number(requestedSize), 50) : 20;
    if (page === 1 && onFirstPage) onFirstPage();
    return {
      ok: true,
      json: async () => ({
        Items: items.slice((page - 1) * size, page * size),
        Page: page,
        PageSize: size,
        Total: items.length,
        TotalPages: Math.ceil(items.length / size),
      }),
    };
  };
  return { calls, restore: () => { globalThis.fetch = originalFetch; } };
}

const ids = (products) => products.map((p) => p.id);

test("limit:0 category fetch walks every page (50/page) in order without duplicates or gaps", async () => {
  const fake = installFakeCatalog(120);
  try {
    const products = await getProductsByCategory("perfumes", { limit: 0 });
    assert.equal(products.length, 120);
    assert.deepEqual(ids(products), Array.from({ length: 120 }, (_, i) => i + 1));
    assert.equal(new Set(ids(products)).size, 120, "no duplicates");
    assert.equal(fake.calls.length, 3, "120 items at 50/page = 3 requests");
    const urls = fake.calls.map((u) => new URL(u, "http://test.local"));
    assert.deepEqual(urls.map((u) => u.searchParams.get("page")), ["1", "2", "3"]);
    assert.ok(urls.every((u) => u.searchParams.get("pageSize") === "50"));
  } finally { fake.restore(); }
});

test("limit:0 search fetch walks every page and preserves the {products,total,...} shape", async () => {
  const fake = installFakeCatalog(120);
  try {
    const result = await searchProducts("perfume", { limit: 0 });
    assert.equal(result.products.length, 120);
    assert.deepEqual(ids(result.products), Array.from({ length: 120 }, (_, i) => i + 1));
    assert.equal(result.total, 120);
    assert.equal(result.totalPages, 3);
    assert.equal(result.page, 1);
    assert.equal(result.pageSize, 50);
    assert.equal(fake.calls.length, 3);
  } finally { fake.restore(); }
});

test("limit:0 with a single page makes exactly one request", async () => {
  const fake = installFakeCatalog(7);
  try {
    const products = await getProductsByCategory("perfumes", { limit: 0 });
    assert.equal(products.length, 7);
    assert.equal(fake.calls.length, 1);
  } finally { fake.restore(); }
});

test("aborting mid-walk stops the loop with AbortError instead of returning partial results", async () => {
  const controller = new AbortController();
  const fake = installFakeCatalog(120, { onFirstPage: () => controller.abort() });
  try {
    await assert.rejects(
      getProductsByCategory("perfumes", { limit: 0, signal: controller.signal }),
      (error) => error.name === "AbortError",
    );
    assert.equal(fake.calls.length, 2, "first page plus the aborted second attempt, nothing further");
  } finally { fake.restore(); }
});

test("limit>0 behaviour is unchanged (single request, sliced result)", async () => {
  const fake = installFakeCatalog(120);
  try {
    const byCategory = await getProductsByCategory("perfumes", { limit: 5 });
    assert.deepEqual(ids(byCategory), [1, 2, 3, 4, 5]);
    assert.equal(fake.calls.length, 1);
    assert.match(fake.calls[0], /pageSize=5/);

    const searched = await searchProducts("perfume", { limit: 5 });
    assert.equal(searched.products.length, 5);
    assert.equal(searched.total, 120, "total still comes from the server response");
    assert.equal(fake.calls.length, 2, "search also made exactly one request");
    assert.doesNotMatch(fake.calls[1], /pageSize=50/, "no fetch-all for limit>0");
  } finally { fake.restore(); }
});

test("calls without limit are unchanged (single default-sized request)", async () => {
  const fake = installFakeCatalog(120);
  try {
    const byCategory = await getProductsByCategory("perfumes", {});
    assert.equal(byCategory.length, 20, "backend default page size applies, as before");
    assert.equal(fake.calls.length, 1);
    assert.doesNotMatch(fake.calls[0], /pageSize=/, "no pageSize sent, as before");

    const all = await getProducts({});
    assert.equal(all.length, 20, "getProducts (Home/Cart path) untouched");
    assert.equal(fake.calls.length, 2);

    const explicitZero = await getProducts({ limit: 0 });
    assert.equal(explicitZero.length, 20, "getProducts limit:0 keeps its previous single-page behaviour");
    assert.equal(fake.calls.length, 3);
  } finally { fake.restore(); }
});
