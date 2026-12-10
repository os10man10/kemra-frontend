import test from "node:test";
import assert from "node:assert/strict";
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

// idForAudience is the pure name/slug -> audienceId derivation used when a
// subcategory is chosen in the product form. Audience ids come from the
// backend seed: Men=1, Women=2, Children=3, Unisex=4, NotSpecified=5.
// Scope note: this covers the derivation function only. The form wiring
// (select onChange, payload) has no DOM harness in this repo and is not
// covered here.
test("idForAudience classifies women before men with English word boundaries", async () => {
  const { idForAudience } = await vite.ssrLoadModule("/src/pages/Admin/AdminProductsWorkspace.jsx");
  const cases = [
    // [category, expected, label]
    [{ name: "Women", slug: "perfumes-women" }, 2, "perfumes-women slug"],
    [{ name: "", slug: "perfumes-women" }, 2, "slug-only perfumes-women"],
    [{ name: "Men", slug: "perfumes-men" }, 1, "perfumes-men slug"],
    [{ name: "Women's Collection", slug: "womens-collection" }, 2, "Women's apostrophe form"],
    [{ name: "نسائي", slug: "perfumes-women" }, 2, "Arabic نسائي with generated women slug"],
    [{ name: "حريمي", slug: "perfumes-women" }, 2, "Arabic حريمي with generated women slug"],
    [{ name: "رجالي", slug: "perfumes-men" }, 1, "Arabic رجالي"],
    [{ name: "أطفال", slug: "kids" }, 3, "Arabic أطفال / kids slug"],
    [{ name: "Kids", slug: "kids" }, 3, "kids"],
    [{ name: "ميكس", slug: "mix" }, 4, "Arabic ميكس / mix slug"],
    [{ name: "Mix", slug: "mix" }, 4, "mix"],
    [{ name: "Moment", slug: "moment" }, 5, "Moment contains men only as a substring"],
    [{ name: "Management", slug: "management" }, 5, "Management contains men only as a substring"],
    [{ name: "Accessories", slug: "accessories" }, 5, "unknown text"],
    [{ name: null, slug: null }, 5, "missing name and slug"],
  ];

  for (const [category, expected, label] of cases) {
    assert.equal(idForAudience(category), expected, label);
  }
});
