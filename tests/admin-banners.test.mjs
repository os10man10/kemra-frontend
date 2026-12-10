import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { createServer } from "vite";
import { tmpdir } from "node:os";
import { join } from "node:path";

// Phase 2E-3 targeted coverage for the banners frontend integration:
//   1. Public banners are fetched without credentials headers beyond same-origin
//   2. Admin CRUD goes through /api/v1/admin/banners with CSRF (stubbed fetch)
//   3. HeroSlider consumes the public API (poster, alignment, overlay, show flags)
//      and falls back to the untouched legacy local banners when it is empty/down
//   4. The admin page loads/saves/deletes through the API with a media-library
//      picker, structured destination modes and no localStorage writes
//
// Coverage note: there is no DOM harness in this repo, so page/component wiring
// is asserted at source level (see admin-media.test.mjs); the service calls are
// exercised behaviourally against a stubbed fetch via Vite SSR loading (the
// service uses extensionless imports that plain Node cannot resolve).
let vite;
let service;

test.before(async () => {
  vite = await createServer({
    appType: "custom",
    logLevel: "silent",
    cacheDir: join(tmpdir(), "kemra-vite-test-cache"),
    server: { middlewareMode: true },
  });
  service = await vite.ssrLoadModule("/src/services/adminBanners.js");
});

test.after(async () => {
  await vite?.close();
});

function stubFetch(handler) {
  const calls = [];
  const original = globalThis.fetch;
  globalThis.fetch = async (url, init = {}) => {
    const call = { url: String(url), init };
    calls.push(call);
    return handler(call);
  };
  return { calls, restore: () => { globalThis.fetch = original; } };
}

const jsonResponse = (payload, status = 200) => ({
  ok: status >= 200 && status < 300,
  status,
  text: async () => JSON.stringify(payload),
});

test("listPublicBanners requests the public catalog route without admin credentials", async () => {
  const { calls, restore } = stubFetch(() => jsonResponse([{ id: 1, title: "Sale" }]));
  try {
    const items = await service.listPublicBanners();
    assert.equal(items.length, 1);
    assert.match(calls[0].url, /\/api\/v1\/catalog\/banners$/);
    assert.equal(calls[0].init.credentials, "same-origin");
    assert.equal(calls[0].init.headers?.["X-CSRF-TOKEN"], undefined);
  } finally {
    restore();
  }
});

test("admin banner CRUD uses /api/v1/admin/banners with CSRF on writes", async () => {
  const { calls, restore } = stubFetch((call) => {
    if (call.url.includes("/api/v1/admin/auth/csrf")) return jsonResponse({ token: "test-csrf" });
    if (call.init.method === "DELETE") return { ok: true, status: 204, text: async () => "" };
    return jsonResponse({ id: 7, title: "Sale" }, call.init.method === "POST" ? 201 : 200);
  });
  try {
    await service.listAdminBanners();
    await service.createAdminBanner({ title: "Sale" });
    await service.updateAdminBanner(7, { title: "Sale 2" });
    await service.deleteAdminBanner(7);
    const bannerCalls = calls.filter((call) => call.url.includes("/api/v1/admin/banners"));
    assert.equal(bannerCalls.length, 4);
    assert.match(bannerCalls[0].url, /\/api\/v1\/admin\/banners\?page=1&pageSize=100$/);
    assert.equal(bannerCalls[1].init.method, "POST");
    assert.equal(bannerCalls[1].init.headers?.["X-CSRF-TOKEN"], "test-csrf");
    assert.equal(bannerCalls[2].init.method, "PUT");
    assert.match(bannerCalls[2].url, /\/api\/v1\/admin\/banners\/7$/);
    assert.equal(bannerCalls[3].init.method, "DELETE");
  } finally {
    restore();
  }
});

const heroSource = await readFile(new URL("../src/components/HeroSlider.jsx", import.meta.url), "utf8");
const pageSource = await readFile(new URL("../src/pages/Admin/AdminBannersPage.jsx", import.meta.url), "utf8");

test("HeroSlider treats a successful empty API response as authoritative and only falls back on failure", () => {
  assert.match(heroSource, /listPublicBanners\(\)/);
  assert.match(heroSource, /getAdminBanners\(\)\.filter\(\(banner\) => banner\.enabled\)/);
  // Success (even empty) replaces state unconditionally; no length guard may
  // resurrect the legacy banners after the admin emptied the server list.
  assert.match(heroSource, /setFromApi\(true\);\s*\n\s*setBanners\(items\.map\(fromApiBanner\)\)/);
  assert.doesNotMatch(heroSource, /!items\.length/);
  assert.match(heroSource, /\.catch\(\(\) => \{ \/\* keep the legacy local banners already in state \*\/ \}\)/);
});

test("HeroSlider renders poster, alignment, overlay and show flags from the public DTO", () => {
  assert.match(heroSource, /poster=\{banner\.posterUrl \|\| undefined\}/);
  assert.match(heroSource, /function alignmentStyle\(banner\)/);
  assert.match(heroSource, /translateX\(-50%\)/);
  assert.match(heroSource, /style=\{alignmentStyle\(banner\)\}/);
  assert.match(heroSource, /hero-overlay/);
  assert.match(heroSource, /showEyebrow !== false/);
  assert.match(heroSource, /showTitle !== false/);
  assert.match(heroSource, /showDescription !== false/);
  assert.match(heroSource, /showButton !== false/);
  assert.match(heroSource, /banner\.categorySlug/);
});

test("admin banners page saves through the API with a media-library picker", () => {
  assert.match(pageSource, /listAdminBanners\(\{ pageSize: 100 \}\)/);
  assert.match(pageSource, /createAdminBanner\(payload\)/);
  assert.match(pageSource, /updateAdminBanner\(banner\.id, payload\)/);
  assert.match(pageSource, /deleteAdminBanner\(id\)/);
  assert.match(pageSource, /listAdminMedia\(\{ kind: purpose === "poster" \? "Image" : "All", pageSize: 24 \}\)/);
  assert.match(pageSource, /uploadAdminMedia\(/);
});

test("admin banners page exposes destination modes, schedule, alignment, overlay and show toggles", () => {
  assert.match(pageSource, /value="link"/);
  assert.match(pageSource, /value="category"/);
  assert.match(pageSource, /value="collection"/);
  assert.match(pageSource, /type="datetime-local"/);
  assert.match(pageSource, /value="center"/);
  assert.match(pageSource, /Overlay opacity/);
  assert.match(pageSource, /showEyebrow: Boolean\(banner\.showEyebrow\)/);
});

test("admin banners page no longer persists banners to browser storage", () => {
  assert.doesNotMatch(pageSource, /saveAdminBanners|storeAdminBannerMedia|localStorage/);
});

test("collection destinations navigate to the collection route; destinationless banners render a non-navigating label", () => {
  // destHref resolves a valid CtaLink first, then category, then the
  // storefront collection route; only a banner with no destination at all
  // returns null and renders the aria-disabled span instead of a dead link.
  assert.match(heroSource, /if \(banner\.collectionSlug\) return `\/collection\/\$\{encodeURIComponent\(banner\.collectionSlug\)\}`;/);
  assert.match(heroSource, /function destHref\(banner\) \{[\s\S]*?return null;\s*\n\}/);
  assert.match(heroSource, /banner\.href === undefined/);
  assert.match(heroSource, /<span className="btn" aria-disabled="true">/);
});

test("partial saves record progress immediately, tolerate already-deleted ids and resync on failure", () => {
  // A 404 on delete means a previous partial save already removed it: retry-safe.
  assert.match(pageSource, /deleteError\?\.status !== 404/);
  // Each completed delete/create is recorded in state inside the loop, so a
  // retry neither re-deletes nor recreates finished banners.
  assert.match(pageSource, /setDeletedIds\(\(current\) => current\.filter\(\(deletedId\) => deletedId !== id\)\)/);
  assert.match(pageSource, /setBanners\(\(current\) => current\.map\(\(item\) => item\.tempId === banner\.tempId/);
  // Partial success reloads server truth and says so instead of claiming success.
  assert.match(pageSource, /Some changes were saved \(\$\{completedOps\} of \$\{totalOps\} operations\)/);
  assert.match(pageSource, /await load\(\)\.catch\(\(\) => \{\}\)/);
});
