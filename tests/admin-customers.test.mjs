import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";

// Source-level checks (no DOM harness in this repo): the Customers page is
// backed by the real Batch 1 customer APIs with CSRF + ETag handling, the
// verification code is displayed once with four-eyes instructions, and the
// old order-derived directory is gone from this page.
const read = (relative) => readFile(new URL(relative, import.meta.url), "utf8");

test("admin customers service targets backend endpoints with CSRF, credentials, and If-Match", async () => {
  const service = await read("../src/services/adminCustomers.js");
  assert.match(service, /const CUSTOMERS_PATH = "\/api\/v1\/admin\/customers"/);
  assert.match(service, /credentials: "include"/);
  assert.match(service, /"X-CSRF-TOKEN"] = await getCsrfToken\(\)/);
  assert.match(service, /headers\["If-Match"\] = etag/);
  for (const fn of [
    "listCustomers", "getCustomer", "createCustomer", "updateCustomer",
    "disableCustomer", "enableCustomer", "listCustomerContacts", "createCustomerContact",
    "updateCustomerContact", "revokeCustomerContact", "issueContactChallenge",
    "completeContactChallenge", "listCustomerAddresses", "createCustomerAddress",
    "updateCustomerAddress", "deleteCustomerAddress", "listCustomerOrders",
    "listCustomerLinkSuggestions",
  ]) {
    assert.match(service, new RegExp(`export async function ${fn}`), `${fn} exported`);
  }
  assert.doesNotMatch(service, /customerReport|listAdminOrders/);
  assert.doesNotMatch(service, /localStorage\.(getItem|setItem|removeItem)/);
});

test("customers page uses backend master data, not order-derived records", async () => {
  const page = await read("../src/pages/Admin/AdminCustomersPage.jsx");
  assert.match(page, /listCustomers\(/);
  assert.match(page, /getCustomer\(/);
  assert.doesNotMatch(page, /customerReport/);
  assert.doesNotMatch(page, /listAdminOrders/);
  assert.match(page, /Loading customers/, "loading state present");
  assert.match(page, /No customers found\./, "empty state present");
  assert.match(page, /role="alert"/, "errors use alert role");
});

test("verification UX shows the code once, relays manually, and requires a second admin", async () => {
  const page = await read("../src/pages/Admin/AdminCustomersPage.jsx");
  assert.match(page, /issued\.code/, "issued code displayed from the issuance response");
  assert.match(page, /shown only once/, "one-time display warning present");
  assert.match(page, /different admin must complete/, "four-eyes instruction present");
  assert.match(page, /completeContactChallenge\(/);
  assert.doesNotMatch(page, /guest-order-links|linkCustomerOrder|Google|Facebook/, "no deferred linking or social login UI");
});

test("contact and address forms reset only after successful saves (F-08) and surface duplicate warnings (F-06)", async () => {
  const page = await read("../src/pages/Admin/AdminCustomersPage.jsx");
  // C-04: resets happen only on success AND only when the current form still
  // equals the submitted snapshot (newer in-flight edits are preserved).
  assert.match(page, /const submittedContact = \{ \.\.\.contactForm \}/, "contact snapshot captured at submit");
  assert.match(page, /const submittedAddress = \{ \.\.\.addressForm \}/, "address snapshot captured at submit");
  assert.match(page, /sameFormValues\(contactFormRef\.current, submittedContact\)/, "contact reset guarded by snapshot comparison");
  assert.match(page, /sameFormValues\(addressFormRef\.current, submittedAddress\)/, "address reset guarded by snapshot comparison");
  assert.match(page, /duplicateWarnings/, "duplicate warnings from the API are displayed");
});

test("customers route is registered under the protected admin layout", async () => {
  const app = await read("../src/App.jsx");
  assert.match(app, /import\("\.\/pages\/Admin\/AdminCustomersPage"\)/);
  assert.match(app, /<Route path="customers" element=\{<RequirePermission permission="customers\.read"><AdminCustomersPage \/><\/RequirePermission>\} \/>/);
  const adminPage = await read("../src/pages/Admin/AdminPage.jsx");
  assert.match(adminPage, /to: "\/admin\/customers"/);
});
