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

function occurrences(source, needle) {
  return source.split(needle).length - 1;
}

test("store settings validators match the backend email and URL boundaries", async () => {
  const { isValidSupportEmail, isWebUrl } =
    await vite.ssrLoadModule("/src/pages/Admin/adminStoreSettings.js");

  const email256 = "a".repeat(248) + "@bbbb.cc";
  const email257 = "a".repeat(249) + "@bbbb.cc";
  assert.equal(email256.length, 256);
  assert.equal(isValidSupportEmail(email256), true);
  assert.equal(isValidSupportEmail(email257), false);
  assert.equal(isValidSupportEmail("support@kemra.com"), true);
  assert.equal(isValidSupportEmail(" support@kemra.com"), false);
  assert.equal(isValidSupportEmail("support@kemra.com "), false);
  assert.equal(isValidSupportEmail(""), false);
  assert.equal(isValidSupportEmail("   "), false);

  const socialPrefix = "https://example.test/";
  const url2048 = socialPrefix + "x".repeat(2048 - socialPrefix.length);
  const url2049 = socialPrefix + "x".repeat(2049 - socialPrefix.length);
  assert.equal(url2048.length, 2048);
  assert.equal(isWebUrl(url2048), true);
  assert.equal(isWebUrl(url2049), false);
  assert.equal(isWebUrl(""), true);
  assert.equal(isWebUrl("   "), true);
  assert.equal(isWebUrl("https://example.test/kemra"), true);
  assert.equal(isWebUrl("javascript:alert(1)"), false);
  assert.equal(isWebUrl("example.test"), false);
});

test("store settings service sends the normalized payload and surfaces field errors", async () => {
  const { saveServerStoreSettings } = await vite.ssrLoadModule("/src/services/storeSettings.js");
  const originalFetch = globalThis.fetch;
  let putBody;
  let putResponder = () => response(200, {});

  try {
    globalThis.fetch = async (url, options = {}) => {
      if (String(url).endsWith("/api/v1/admin/auth/csrf")) {
        return response(200, { token: "csrf-token" });
      }
      if (options.method === "PUT") {
        putBody = JSON.parse(options.body);
        return putResponder();
      }
      return response(200, {});
    };

    const draft = {
      supportEmail: "support@kemra.com",
      footerDescription: "Kemra footer",
      lowStockThreshold: "7",
      socials: { instagram: " https://example.test/kemra ", facebook: undefined, whatsapp: "", tiktok: null },
    };

    putResponder = () => response(400, {
      title: "One or more validation errors occurred.",
      errors: {
        supportEmail: ["Customer support email is required."],
        "socials.instagram": ["Enter a valid http or https link, or leave it empty."],
      },
    });
    await assert.rejects(saveServerStoreSettings(draft), (error) => {
      assert.match(error.message, /Customer support email is required\./);
      assert.equal(error.status, 400);
      assert.equal(error.fieldErrors.supportEmail[0], "Customer support email is required.");
      assert.equal(error.fieldErrors["socials.instagram"][0], "Enter a valid http or https link, or leave it empty.");
      return true;
    });

    putResponder = () => response(503, {
      title: "Store settings could not be saved.",
      detail: "The store settings store is unavailable.",
    });
    await assert.rejects(saveServerStoreSettings(draft), (error) => {
      // Server free-text detail is never echoed; status-mapped generic message only.
      assert.equal(error.message, "Store settings are temporarily unavailable.");
      assert.equal(error.status, 503);
      assert.equal(error.fieldErrors, null);
      return true;
    });

    putResponder = () => response(200, {
      supportEmail: "support@kemra.com",
      footerDescription: "Kemra footer",
      lowStockThreshold: 7,
      socials: { instagram: "https://example.test/kemra", facebook: null, whatsapp: null, tiktok: null },
    });
    const saved = await saveServerStoreSettings(draft);
    assert.equal(putBody.lowStockThreshold, 7);
    assert.equal(putBody.socials.facebook, "");
    assert.equal(putBody.socials.whatsapp, "");
    assert.equal(saved.lowStockThreshold, 7);
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("store settings service defaults a missing threshold instead of zero", async () => {
  const { getServerStoreSettings } = await vite.ssrLoadModule("/src/services/storeSettings.js");
  const originalFetch = globalThis.fetch;
  let getPayload;

  try {
    globalThis.fetch = async () => response(200, getPayload);

    getPayload = { supportEmail: "a@b.co", footerDescription: "", socials: {} };
    assert.equal((await getServerStoreSettings()).lowStockThreshold, 4);

    getPayload = { supportEmail: "a@b.co", footerDescription: "", lowStockThreshold: null, socials: {} };
    assert.equal((await getServerStoreSettings()).lowStockThreshold, 4);

    getPayload = { supportEmail: "a@b.co", footerDescription: "", lowStockThreshold: 12, socials: {} };
    assert.equal((await getServerStoreSettings()).lowStockThreshold, 12);
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("store settings page blocks editing and saving until the first load succeeds", async () => {
  const page = await readFile(new URL("../src/pages/Admin/AdminStoreSettingsPage.jsx", import.meta.url), "utf8");
  const saveStart = page.indexOf("const save = async");
  const resetStart = page.indexOf("const reset", saveStart);
  assert.ok(saveStart >= 0 && resetStart > saveStart, "save/reset segments must exist");
  const saveSegment = page.slice(saveStart, resetStart);

  assert.match(page, /const \[isLoaded, setIsLoaded\] = useState\(false\)/);
  assert.match(page, /void loadSettings\(\)/);
  assert.match(page, /setIsLoaded\(true\)/);
  assert.match(page, /Retry loading settings/);

  assert.match(saveSegment, /if \(!isLoaded\)/);
  assert.match(saveSegment, /Store settings have not loaded yet\. Reload them before saving\./);
  assert.ok(
    occurrences(page, "disabled={!isLoaded}") >= 6,
    "save buttons and every input must stay disabled until loaded",
  );
  // A failed PUT keeps the user's typed values in state; only the error changes.
  assert.ok(!saveSegment.includes("setSettings(emptyServerStoreSettings)"));
});
