import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { createServer } from "vite";
import { tmpdir } from "node:os";
import { join } from "node:path";

// Phase 2E-1 targeted coverage for the media library UI changes:
//   1. listAdminMedia forwards `kind` (omitted -> no param -> backend Image default)
//   2. Image/Video/All filter buttons reset pagination before switching kind
//   3. MP4/WebM upload accepted with the 50MiB client-side video ceiling
//   4. No Canvas compression is applied to video on this page
//   5. Video previews use <video> (controls in the inspector)
//   6. Banner usage counts are displayed and included in the local fallback
//   7. Existing image behaviour (preview, alt text, delete gating, copy URL) is preserved
//
// Coverage note: there is no DOM harness in this repo, so the page-level
// wiring is asserted at source level (the established pattern for page
// tests here, see admin-collections-linking.test.mjs); actual DOM clicks
// are NOT verified. The service-level kind forwarding IS exercised
// behaviourally against a stubbed fetch (no network is touched); the
// service is loaded through Vite SSR (as in admin-audience.test.mjs)
// because its extensionless "./auth" import does not resolve in plain Node.
let vite;
let listAdminMedia;

test.before(async () => {
  vite = await createServer({
    appType: "custom",
    logLevel: "silent",
    cacheDir: join(tmpdir(), "kemra-vite-test-cache"),
    server: { middlewareMode: true },
  });
  ({ listAdminMedia } = await vite.ssrLoadModule("/src/services/adminMedia.js"));
});

test.after(async () => {
  await vite?.close();
});

async function listUrl(options) {
  const calls = [];
  const originalFetch = globalThis.fetch;
  globalThis.fetch = async (url) => {
    calls.push(String(url));
    return {
      ok: true,
      status: 200,
      text: async () => JSON.stringify({ items: [], page: 1, pageSize: 24, total: 0, totalPages: 0 }),
    };
  };
  try {
    await listAdminMedia(options);
  } finally {
    globalThis.fetch = originalFetch;
  }
  assert.equal(calls.length, 1);
  return new URL(calls[0], "http://test.local");
}

test("listAdminMedia forwards kind=Video and kind=All to the request URL", async () => {
  const video = await listUrl({ kind: "Video" });
  assert.equal(video.searchParams.get("kind"), "Video");
  const all = await listUrl({ kind: "All" });
  assert.equal(all.searchParams.get("kind"), "All");
});

test("listAdminMedia without kind sends no kind param (backend Image default preserved)", async () => {
  const url = await listUrl({ search: "  " });
  assert.equal(url.searchParams.has("kind"), false);
  const blank = await listUrl({ kind: "   " });
  assert.equal(blank.searchParams.has("kind"), false);
});

test("listAdminMedia keeps search/page/pageSize alongside kind", async () => {
  const url = await listUrl({ kind: "Video", search: "clip", page: 2, pageSize: 12 });
  assert.equal(url.searchParams.get("kind"), "Video");
  assert.equal(url.searchParams.get("search"), "clip");
  assert.equal(url.searchParams.get("page"), "2");
  assert.equal(url.searchParams.get("pageSize"), "12");
});

const pageSource = await readFile(new URL("../src/pages/Admin/AdminMediaPage.jsx", import.meta.url), "utf8");

test("kind filter defaults to Image and its buttons reset pagination then switch kind", () => {
  assert.match(pageSource, /const \[kind, setKind\] = useState\("Image"\)/);
  assert.match(pageSource, /value: "Image", label: "Images"/);
  assert.match(pageSource, /value: "Video", label: "Videos"/);
  assert.match(pageSource, /value: "All", label: "All"/);
  const filter = pageSource.match(/admin-media-kind-filter[\s\S]*?onClick=\{\(\) => \{([^}]*)\}\}/);
  assert.ok(filter, "kind filter group with a click handler exists");
  assert.match(filter[1], /setPage\(1\)/);
  assert.match(filter[1], /setKind\(filter\.value\)/);
});

test("upload accepts MP4/WebM with a 50MiB video ceiling and no new image size limit", () => {
  assert.match(pageSource, /accept="image\/png,image\/jpeg,image\/gif,image\/webp,video\/mp4,video\/webm"/);
  assert.match(pageSource, /const MAX_VIDEO_BYTES = 50 \* 1024 \* 1024/);
  assert.match(pageSource, /isVideoFile\(file\) && file\.size > MAX_VIDEO_BYTES/);
  assert.doesNotMatch(pageSource, /MAX_IMAGE_BYTES|file\.size > 10 \* 1024/);
});

test("video is never routed through Canvas compression on the media page", () => {
  assert.doesNotMatch(pageSource, /createElement\(["']canvas["']\)|\.toBlob\(|prepareBannerImage/);
});

test("video previews use <video> in grid and details, with controls in the inspector", () => {
  assert.match(pageSource, /<video src=\{media\.url\} muted playsInline preload="metadata"/);
  assert.match(pageSource, /<video className="admin-media-inspector-image admin-media-inspector-video"[^>]*\bcontrols\b/);
});

test("banner usage counts are in the local fallback and in the inspector breakdown", () => {
  const fallback = pageSource.match(/function usageCount\(media\) \{([\s\S]*?)\n\}/);
  assert.ok(fallback, "local usageCount fallback exists");
  assert.match(fallback[1], /bannerMediaCount/);
  assert.match(fallback[1], /bannerPosterCount/);
  assert.match(pageSource, /\["bannerMediaCount", "Banner media"\]/);
  assert.match(pageSource, /\["bannerPosterCount", "Banner posters"\]/);
  assert.match(pageSource, /usageBreakdown\(selected\)\.map/);
});

test("existing image behaviour is preserved (img preview, alt save, delete gating, copy URL)", () => {
  assert.match(pageSource, /<img src=\{media\.url\}/);
  assert.match(pageSource, /updateAdminMediaAltText\(selected\.id, altDraft\)/);
  assert.match(pageSource, /await deleteAdminMedia\(media\.id\)/);
  assert.match(pageSource, /disabled=\{uses > 0 \|\| deletingId !== null\}/);
  assert.match(pageSource, /navigator\.clipboard\.writeText/);
});
