// Focused WP0 tests with deterministic MOCKED HTTP (no live backend, no SQL, no dummyjson).
import assert from "node:assert/strict";

const calls = [];
let responder = () => ({ ok: true, json: async () => ({}) });
globalThis.fetch = async (url, init) => {
  calls.push({ url, init });
  return responder(url, init);
};

const {
  getProducts, getProductsByCategory, getProduct, getProductCategories, searchProducts,
  ProductNotFoundError, CatalogRequestError, adaptProductDetail, adaptProductListItem, adaptCategory,
} = await import("../src/services/products.js");

function reset(r) { calls.length = 0; responder = r; }

// ---- Categories ----
reset(() => ({ ok: true, json: async () => ([{ Id: 1, Slug: "fragrances", Name: "Kemra Perfumes", Position: 0, IsComingSoon: false, IsVisible: true }]) }));
const cats = await getProductCategories();
assert.equal(calls[0].url.endsWith("/api/v1/catalog/categories"), true, "categories endpoint");
assert.deepEqual(cats[0], { id: 1, slug: "fragrances", name: "Kemra Perfumes", position: 0, isComingSoon: false });
reset(() => ({ ok: true, json: async () => ([]) }));
assert.deepEqual(await getProductCategories(), []);
reset(() => ({ ok: false, status: 500, json: async () => ({}) }));
await assert.rejects(getProductCategories(), CatalogRequestError);

// ---- Product listing + supported filters + pagination ----
reset(() => ({ ok: true, json: async () => ({ Items: [{ Id: 7, Title: "A", Brand: "Kemra", CategorySlug: "fragrances", CategoryName: "Kemra Perfumes", AudienceCode: "Men", Price: { Min: 10, Max: 20 }, ImageUrl: "https://img/x.jpg", PublicationStatus: "published" }], Page: 1, PageSize: 20, Total: 1, TotalPages: 1 }) }));
const list = await getProducts({ page: 1, pageSize: 20 });
assert.ok(calls[0].url.includes("/api/v1/catalog/products"), "products endpoint");
assert.ok(calls[0].url.includes("page=1") && calls[0].url.includes("pageSize=20"), "paging params");
assert.equal(list[0].id, 7); assert.equal(list[0].price, 10); assert.equal(list[0].publicationStatus, "published"); assert.equal(list[0].categorySlug, "fragrances");
// no dummyjson, no invented fields
assert.ok(!calls[0].url.includes("dummyjson"), "no dummyjson");
assert.equal(list[0].stock, null);

// filters
reset(() => ({ ok: true, json: async () => ({ Items: [], Page: 1, PageSize: 20, Total: 0, TotalPages: 0 }) }));
await getProductsByCategory("fragrances", { collectionSlug: "summer", audience: "Men", page: 2, pageSize: 5 });
const u = calls[0].url;
assert.ok(u.includes("categorySlug=fragrances"), "categorySlug");
assert.ok(u.includes("collectionSlug=summer"), "collectionSlug");
assert.ok(u.includes("audienceCode=Men"), "audienceCode");
assert.ok(u.includes("page=2") && u.includes("pageSize=5"), "paging");
assert.ok(!u.includes("categorySlug=mens-shoes"), "no invented slug");

// search
reset(() => ({ ok: true, json: async () => ({ Items: [], Page: 1, PageSize: 20, Total: 0, TotalPages: 0 }) }));
const s = await searchProducts("rose", { categorySlug: "fragrances" });
assert.ok(calls[0].url.includes("search=rose"), "search param");
assert.equal(s.total, 0);

// empty results
reset(() => ({ ok: true, json: async () => ({ Items: [], Page: 1, PageSize: 20, Total: 0, TotalPages: 0 }) }));
assert.deepEqual((await getProducts()), []);
// non-success HTTP
reset(() => ({ ok: false, status: 500, json: async () => ({}) }));
await assert.rejects(getProducts(), CatalogRequestError);
// network failure -> error, NOT empty-as-success, NOT mock
reset(() => { throw new TypeError("fetch failed"); });
await assert.rejects(getProducts(), CatalogRequestError);

// ---- Product details ----
reset(() => ({ ok: true, json: async () => ({
  Id: 42, Slug: "rose", Title: "Rose", Description: "d", Brand: "Kemra",
  Category: { Slug: "fragrances", Name: "Kemra Perfumes" }, Audience: { Code: "Women", Label: "Women" },
  Price: { Min: 10, Max: 10 }, CompareAtPrice: 12, PublicationStatus: "published",
  Images: [{ Url: "https://img/a.jpg", AltText: "a" }, { Url: "https://img/b.jpg", AltText: null }],
  Variants: [{ Id: 9, Sku: "R-9", Price: 10, CompareAtPrice: 12, Options: [{ GroupId: 1, GroupKey: "volume", GroupLabel: "Size", OptionValueId: 3, Value: "50 ml", Label: "50 ml", Swatch: null }] }],
}) }));
const detail = await getProduct(42);
assert.ok(calls[0].url.endsWith("/api/v1/catalog/products/42"), "detail id path");
assert.equal(detail.id, 42); assert.equal(detail.variants[0].id, 9); assert.equal(detail.variants[0].options.volume, "50 ml");
assert.deepEqual(detail.images, ["https://img/a.jpg", "https://img/b.jpg"]); assert.equal(detail.thumbnail, "https://img/a.jpg");
assert.equal(detail.variantOptions[0].key, "volume"); assert.equal(detail.variantOptions[0].options[0].value, "50 ml");
assert.equal(detail.stock, null); assert.ok(!("stock" in detail.variants[0]) === false); assert.equal(detail.variants[0].stock, null);
// 404 -> ProductNotFoundError; other error -> CatalogRequestError; NOT not-found
reset(() => ({ ok: false, status: 404, json: async () => ({}) }));
await assert.rejects(getProduct(999), ProductNotFoundError);
reset(() => ({ ok: false, status: 500, json: async () => ({}) }));
await assert.rejects(getProduct(999), (e) => e instanceof CatalogRequestError && !(e instanceof ProductNotFoundError));
reset(() => { throw new TypeError("network"); });
await assert.rejects(getProduct(999), (e) => e instanceof CatalogRequestError && !(e instanceof ProductNotFoundError));

// ---- adapter safety: null/empty/missing; no invented values; IDs preserved ----
const a = adaptProductDetail({ Id: 5, Title: "x", Price: { Min: 1, Max: 1 }, Images: [], Variants: [], Category: { Slug: "c", Name: "n" }, Audience: { Code: "Men", Label: "Men" } });
assert.deepEqual(a.images, []); assert.equal(a.thumbnail, null); assert.deepEqual(a.variants, []); assert.equal(a.stock, null); assert.equal(a.id, 5);
const l = adaptProductListItem({ Id: 3, Title: "t", Price: { Min: 2, Max: 2 }, CategorySlug: "c", AudienceCode: "Men" });
assert.equal(l.imageUrl, null); assert.deepEqual(l.images, []); assert.equal(l.stock, null); assert.equal(l.publicationStatus, "published");
assert.equal(adaptCategory({ Id: 1, Slug: "s", Name: "n", Position: 2, IsComingSoon: true }).slug, "s");
// no active/unlisted rewriting; backend authoritative
assert.equal(adaptProductListItem({ Id: 1, Title: "t", Price: { Min: 1, Max: 1 }, PublicationStatus: "published" }).publicationStatus, "published");

console.log("kemra catalog WP0 checks passed (mocked HTTP; not live API verification)");
