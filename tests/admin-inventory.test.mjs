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

function segment(source, startMarker, endMarker) {
  const start = source.indexOf(startMarker);
  assert.ok(start >= 0, `missing segment start: ${startMarker}`);
  const end = source.indexOf(endMarker, start + startMarker.length);
  assert.ok(end > start, `missing segment end: ${endMarker}`);
  return source.slice(start, end);
}

function occurrences(source, needle) {
  return source.split(needle).length - 1;
}

test("inventory adjustment validation enforces quantity, note and Other boundaries", async () => {
  const { validateAdjustmentDraft, validateBulkDraft, MAX_ADJUSTMENT_NOTE_LENGTH, MAX_INVENTORY_QUANTITY } =
    await vite.ssrLoadModule("/src/pages/Admin/adminInventoryValidation.js");

  assert.equal(MAX_INVENTORY_QUANTITY, 2147483647);
  assert.equal(MAX_ADJUSTMENT_NOTE_LENGTH, 2000);

  // Quantity must be a whole, non-negative number within the backend int range.
  assert.equal(validateAdjustmentDraft({ quantityText: "0", reason: "Received", note: "" }), null);
  assert.equal(validateAdjustmentDraft({ quantityText: "2147483647", reason: "Received", note: "" }), null);
  assert.equal(validateAdjustmentDraft({ quantityText: " 12 ", reason: "Received", note: "" }), null);
  for (const invalid of ["", "-1", "1.5", "abc", "2147483648", "999999999999999999999"]) {
    assert.match(
      validateAdjustmentDraft({ quantityText: invalid, reason: "Received", note: "" }),
      /whole number/,
      `quantity ${JSON.stringify(invalid)} must be rejected`,
    );
  }

  // Note boundary: exactly 2000 characters is accepted, 2001 is rejected.
  assert.equal(
    validateAdjustmentDraft({ quantityText: "5", reason: "Received", note: "x".repeat(2000) }),
    null,
  );
  assert.match(
    validateAdjustmentDraft({ quantityText: "5", reason: "Received", note: "x".repeat(2001) }),
    /2000/,
  );

  // Reason Other always requires a non-empty note.
  assert.equal(
    validateAdjustmentDraft({ quantityText: "5", reason: "Other", note: "" }),
    "Add a note when the reason is Other.",
  );
  assert.equal(
    validateAdjustmentDraft({ quantityText: "5", reason: "Other", note: "   " }),
    "Add a note when the reason is Other.",
  );
  assert.equal(validateAdjustmentDraft({ quantityText: "5", reason: "Other", note: "counted" }), null);
  assert.equal(validateAdjustmentDraft({ quantityText: "5", reason: "Received", note: "" }), null);

  // Bulk rows share the same boundaries and require a reason per row.
  assert.equal(validateBulkDraft({ quantityText: "7", reason: "Inventory count", note: "" }), null);
  assert.match(validateBulkDraft({ quantityText: "2147483648", reason: "Received", note: "" }), /whole quantity/);
  assert.equal(
    validateBulkDraft({ quantityText: "7", reason: "", note: "" }),
    "Choose a reason for every selected row.",
  );
  assert.equal(
    validateBulkDraft({ quantityText: "7", reason: "Other", note: "" }),
    "Add a short note for every row with the reason Other.",
  );
  assert.match(
    validateBulkDraft({ quantityText: "7", reason: "Received", note: "y".repeat(2001) }),
    /2000/,
  );
  assert.equal(
    validateBulkDraft({ quantityText: "7", reason: "Received", note: "y".repeat(2000) }),
    null,
  );
});

test("inventory save reports success before refresh and keeps refresh failures separate", async () => {
  const page = await readFile(new URL("../src/pages/Admin/AdminInventoryPage.jsx", import.meta.url), "utf8");
  const reload = segment(page, "const reloadInventory", "const rows = useMemo");
  const save = segment(page, "const saveAdjustment", "const allVisibleSelected");
  const bulk = segment(page, "const saveBulk", '<div className="admin-inventory-page">');

  // Single save: the success notice is set before the refresh is attempted.
  const noticeIndex = save.indexOf("inventory saved to the Admin API.");
  const reloadIndex = save.indexOf("await reloadInventory({ saved: true })");
  assert.ok(noticeIndex >= 0 && reloadIndex > noticeIndex, "single save must report success before refreshing");

  // Bulk save: the same separation for the batch notice.
  const bulkNoticeIndex = bulk.indexOf("Inventory saved to the Admin API for");
  const bulkReloadIndex = bulk.indexOf("await reloadInventory({ saved: true })");
  assert.ok(bulkNoticeIndex >= 0 && bulkReloadIndex > bulkNoticeIndex, "bulk save must report success before refreshing");

  // A refresh failure after a committed save is a separate warning, never a save failure.
  assert.match(reload, /Inventory was saved, but the latest quantities could not be reloaded\./);
  assert.match(reload, /Inventory was saved, but recent activity could not be refreshed\./);
  assert.ok(!reload.includes("could not be saved"), "refresh path must not claim the save failed");
});

test("inventory 409 reloads stock and ETag, preserves drafts and never auto-retries", async () => {
  const page = await readFile(new URL("../src/pages/Admin/AdminInventoryPage.jsx", import.meta.url), "utf8");
  const reload = segment(page, "const reloadInventory", "const rows = useMemo");
  const save = segment(page, "const saveAdjustment", "const allVisibleSelected");
  const bulk = segment(page, "const saveBulk", '<div className="admin-inventory-page">');

  // Single adjustment: 409 reloads and rebinds the row (including its ETag) while
  // leaving the quantity/reason/note state untouched for explicit resubmission.
  assert.match(save, /error\.status === 409/);
  assert.match(save, /reloadInventory\(\{ matchRow: submittedRow, saved: false \}\)/);
  assert.match(save, /review your draft and apply again/);
  assert.match(reload, /setAdjustmentRow\(matched\)/);
  assert.equal(occurrences(save, "adjustAdminInventory(["), 1, "catch block must not resubmit automatically");
  assert.ok(!save.includes('setAdjustmentQuantity("")'), "quantity draft must be preserved");
  assert.ok(!save.includes('setAdjustmentReason("")'), "reason draft must be preserved");
  assert.ok(!save.includes('setAdjustmentNote("")'), "note draft must be preserved");

  // Bulk: 409 reloads quantities/ETags, keeps every draft, and never resubmits.
  assert.match(bulk, /error\.status === 409/);
  assert.match(bulk, /review your drafts and apply again/);
  assert.equal(occurrences(bulk, "adjustAdminInventory(changes)"), 1, "bulk catch must not resubmit automatically");
  assert.ok(!bulk.includes("setBulkDrafts({})"), "bulk drafts must be preserved");
});

test("inventory page wires the shared validation helpers and note limits", async () => {
  const page = await readFile(new URL("../src/pages/Admin/AdminInventoryPage.jsx", import.meta.url), "utf8");

  assert.match(page, /validateAdjustmentDraft\(\{ quantityText, reason: adjustmentReason, note: adjustmentNote \}\)/);
  assert.match(page, /validateBulkDraft\(\{ quantityText: draft\.quantity, reason: draft\.reason, note: draft\.note \}\)/);
  assert.ok(occurrences(page, 'maxLength="2000"') >= 2, "both note fields must cap input at the backend limit");
});
