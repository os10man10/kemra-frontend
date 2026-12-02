import assert from "node:assert/strict";
import { resolveProductsApiBaseUrl, KEMRA_CATALOG_PREFIX } from "../src/services/productsApiBaseUrl.js";

function rejects(fn, message) {
  let threw = false;
  try { fn(); } catch { threw = true; }
  assert.equal(threw, true, message);
}

// ---- API base URL ----
// Development default: same-origin; Vite proxy '/api' -> Kemra.Api. NOT dummyjson. NOT silent mock.
assert.equal(resolveProductsApiBaseUrl(undefined, { prod: false }), "");
assert.equal(resolveProductsApiBaseUrl("", { prod: false }), "");
assert.equal(resolveProductsApiBaseUrl(null, { prod: false }), "");

// Production requires explicit HTTPS KEMRA origin; no dummyjson default; no empty->default.
rejects(() => resolveProductsApiBaseUrl(undefined, { prod: true }), "prod missing config rejected");
rejects(() => resolveProductsApiBaseUrl("", { prod: true }), "prod empty rejected");
rejects(() => resolveProductsApiBaseUrl("http://api.example.com", { prod: true }), "prod external http rejected");
rejects(() => resolveProductsApiBaseUrl("http://api.example.com/", { prod: true }), "prod external http trailing slash rejected");
rejects(() => resolveProductsApiBaseUrl("http://localhost:5080", { prod: true }), "prod localhost http rejected");
rejects(() => resolveProductsApiBaseUrl("http://127.0.0.1:5080", { prod: true }), "prod 127.0.0.1 http rejected");
rejects(() => resolveProductsApiBaseUrl("http://[::1]:5080", { prod: true }), "prod ipv6 loopback http rejected");
assert.equal(resolveProductsApiBaseUrl("https://api.example.com", { prod: true }), "https://api.example.com");
assert.equal(resolveProductsApiBaseUrl("https://api.example.com/", { prod: true }), "https://api.example.com");

// Localhost/loopback HTTP allowed ONLY for development.
assert.equal(resolveProductsApiBaseUrl("http://localhost:5080", { prod: false }), "http://localhost:5080");
assert.equal(resolveProductsApiBaseUrl("http://127.0.0.1:5080", { prod: false }), "http://127.0.0.1:5080");
assert.equal(resolveProductsApiBaseUrl("http://[::1]:5080", { prod: false }), "http://[::1]:5080");

// Bare host without scheme rejected. No silent guessing.
rejects(() => resolveProductsApiBaseUrl("api.example.com", { prod: true }), "bare host rejected");
rejects(() => resolveProductsApiBaseUrl("api.example.com", { prod: false }), "bare host rejected dev");

// No duplicated KEMRA prefix. Base must not include /api or /api/v1.
rejects(() => resolveProductsApiBaseUrl("https://api.example.com/api", { prod: true }), "/api duplicated rejected");
rejects(() => resolveProductsApiBaseUrl("https://api.example.com/api/v1", { prod: true }), "/api/v1 duplicated rejected");
rejects(() => resolveProductsApiBaseUrl("https://api.example.com/api/v1/", { prod: true }), "/api/v1 trailing rejected");
assert.equal(KEMRA_CATALOG_PREFIX, "/api/v1/catalog");

// No dummyjson default/fallback; explicitly configuring dummyjson is rejected for the public storefront.
rejects(() => resolveProductsApiBaseUrl("https://dummyjson.com", { prod: true }), "dummyjson rejected");
rejects(() => resolveProductsApiBaseUrl("https://dummyjson.com", { prod: false }), "dummyjson rejected dev");
assert.equal(resolveProductsApiBaseUrl("", { prod: false }), "");

console.log("products api guard checks passed");