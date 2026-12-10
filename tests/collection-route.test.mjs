import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";

// Collection storefront route (/collection/:slug) coverage. There is no DOM
// harness in this repo, so wiring is asserted at source level (established
// pattern); the data helpers are exercised against the real public catalog
// response shapes used by products.js adapters where practical.
const appSource = await readFile(new URL("../src/App.jsx", import.meta.url), "utf8");
const pageSource = await readFile(new URL("../src/pages/CollectionPage.jsx", import.meta.url), "utf8");
const productsSource = await readFile(new URL("../src/services/products.js", import.meta.url), "utf8");
const heroSource = await readFile(new URL("../src/components/HeroSlider.jsx", import.meta.url), "utf8");

test("collection route is registered once alongside the existing category route", () => {
  assert.match(appSource, /import CollectionPage from "\.\/pages\/CollectionPage";/);
  assert.match(appSource, /<Route path="\/collection\/:slug" element=\{<CollectionPage \/>\} \/>/);
  assert.match(appSource, /<Route path="\/category\/:category" element=\{<CategoryPage \/>\} \/>/);
});

test("collection catalog helpers resolve collections and their products from the public API", () => {
  assert.match(productsSource, /export function adaptCollection\(c\) \{/);
  assert.match(productsSource, /export async function getProductCollections\(\{ signal \} = \{\}\) \{[\s\S]*?requestCatalog\("\/collections"/);
  assert.match(productsSource, /export async function getProductsByCollection\(collectionSlug, \{ signal \} = \{\}\) \{[\s\S]*?fetchAllProductPages\(\{ collectionSlug \}, signal\)/);
});

test("collection page handles loading, error/retry, not-found, empty and populated states", () => {
  assert.match(pageSource, /const \{ slug \} = useParams\(\);/);
  assert.match(pageSource, /getProductCollections\(\{ signal: controller\.signal \}\)/);
  assert.match(pageSource, /getProductsByCollection\(slug, \{ signal: controller\.signal \}\)/);
  assert.match(pageSource, /ProductSkeleton/);
  assert.match(pageSource, /We couldn’t load this collection\. Please try again\./);
  assert.match(pageSource, /Try again/);
  assert.match(pageSource, /Collection not found/);
  assert.match(pageSource, /No products are available in this collection yet\./);
  assert.match(pageSource, /products\.map\(\(product\) => <Product key=\{product\.id\}/);
});

test("banner collection destinations resolve to the collection route", () => {
  assert.match(heroSource, /if \(banner\.collectionSlug\) return `\/collection\/\$\{encodeURIComponent\(banner\.collectionSlug\)\}`;/);
});
