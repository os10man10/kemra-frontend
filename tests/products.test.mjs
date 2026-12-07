import test from "node:test";
import assert from "node:assert/strict";

// Storefront adapters are pure (no DOM); import.meta.env is undefined under node -> `?? {}`.
const { adaptProductListItem, adaptProductDetail, adaptCategory } = await import("../src/services/products.js");

test("product card uses primary image only", () => {
  const p = adaptProductListItem({
    id: 1, title: "X", imageUrl: "/api/v1/media/content/key1", imageAltText: "alt",
  });
  assert.equal(p.images.length, 1);
  assert.ok(p.thumbnail.endsWith("/api/v1/media/content/key1"));
});

test("product without image yields empty images, no fabricated image", () => {
  const p = adaptProductListItem({ id: 2, title: "NoImg" });
  assert.deepEqual(p.images, []);
  assert.equal(p.thumbnail, null);
  assert.equal(p.imageUrl, null);
});

test("product detail preserves ordered gallery + per-image alt", () => {
  const p = adaptProductDetail({
    id: 3, title: "G", images: [
      { url: "/api/v1/media/content/a", altText: "first" },
      { url: "/api/v1/media/content/b", altText: "second" },
    ],
  });
  assert.equal(p.images.length, 2);
  assert.equal(p.imageEntries[0].altText, "first");
  assert.equal(p.imageEntries[1].altText, "second");
  assert.ok(p.images[0].endsWith("/api/v1/media/content/a"));
});

test("product detail with no images is safe", () => {
  const p = adaptProductDetail({ id: 4, title: "none", images: [] });
  assert.deepEqual(p.images, []);
  assert.equal(p.thumbnail, null);
});

test("category adapter carries dynamic department fields", () => {
  const c = adaptCategory({ slug: "accessories", name: "Accessories", position: 2, showOnHome: true, imageUrl: "/api/v1/media/content/x", isComingSoon: false });
  assert.equal(c.slug, "accessories");
  assert.equal(c.showOnHome, true);
  assert.ok((c.imageUrl || "").endsWith("/api/v1/media/content/x"));
  assert.equal(c.isComingSoon, false);
});
