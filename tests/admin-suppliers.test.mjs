import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";

// Source-level checks: Suppliers admin is backed by the real Batch 1 supplier
// APIs (CSRF + credentials + If-Match), routed and linked from the dashboard.
const read = (relative) => readFile(new URL(relative, import.meta.url), "utf8");

test("admin suppliers service targets backend endpoints with CSRF, credentials, and If-Match", async () => {
  const service = await read("../src/services/adminSuppliers.js");
  assert.match(service, /const SUPPLIERS_PATH = "\/api\/v1\/admin\/suppliers"/);
  assert.match(service, /credentials: "include"/);
  assert.match(service, /"X-CSRF-TOKEN"] = await getCsrfToken\(\)/);
  assert.match(service, /headers\["If-Match"\] = etag/);
  for (const fn of [
    "listSuppliers", "getSupplier", "createSupplier", "updateSupplier",
    "disableSupplier", "enableSupplier", "listSupplierContacts", "createSupplierContact",
    "updateSupplierContact", "deleteSupplierContact", "listSupplierAddresses",
    "createSupplierAddress", "updateSupplierAddress", "deleteSupplierAddress",
  ]) {
    assert.match(service, new RegExp(`export async function ${fn}`), `${fn} exported`);
  }
  assert.doesNotMatch(service, /localStorage\.(getItem|setItem|removeItem)/);
});

test("suppliers page uses backend APIs with loading, empty, and alert states", async () => {
  const page = await read("../src/pages/Admin/AdminSuppliersPage.jsx");
  assert.match(page, /listSuppliers\(/);
  assert.match(page, /Loading suppliers/, "loading state present");
  assert.match(page, /No suppliers found\./, "empty state present");
  assert.match(page, /role="alert"/, "errors use alert role");
  assert.doesNotMatch(page, /purchaseOrder|purchase-order|goodsReceipt|supplierInvoice/i, "no procurement document UI in Batch 1 (payment-terms fields are master data, not payments)");
});

test("supplier create/update surface duplicate legal-name warnings without blocking (F-06)", async () => {
  const page = await read("../src/pages/Admin/AdminSuppliersPage.jsx");
  assert.match(page, /duplicateWarnings/, "duplicate warnings from the API are displayed");
});

test("suppliers route and dashboard entry are registered", async () => {
  const app = await read("../src/App.jsx");
  assert.match(app, /import\("\.\/pages\/Admin\/AdminSuppliersPage"\)/);
  assert.match(app, /<Route path="suppliers" element=\{<RequirePermission permission="suppliers\.read"><AdminSuppliersPage \/><\/RequirePermission>\} \/>/);
  const adminPage = await read("../src/pages/Admin/AdminPage.jsx");
  assert.match(adminPage, /to: "\/admin\/suppliers"/);
  assert.match(adminPage, /to="\/admin\/suppliers"/);
});
