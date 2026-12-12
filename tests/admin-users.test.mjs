import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";

// Source-level checks (no DOM harness in this repo): the Admin Users page and
// service are wired to the real backend endpoints with CSRF + credentials,
// sensitive actions confirm first, and no browser-local persistence is used.
const read = (relative) => readFile(new URL(relative, import.meta.url), "utf8");

test("admin users service targets the backend endpoints with CSRF and credentials", async () => {
  const service = await read("../src/services/adminUsers.js");
  assert.match(service, /const USERS_PATH = "\/api\/v1\/admin\/users"/);
  assert.match(service, /credentials: "include"/);
  assert.match(service, /"X-CSRF-TOKEN"] = await getCsrfToken\(\)/);
  for (const fn of ["listAdminUsers", "createAdminUser", "disableAdminUser", "enableAdminUser", "setAdminUserRoles", "grantRolePermissions", "revokeRolePermissions", "resetAdminUserPassword"]) {
    assert.match(service, new RegExp(`export async function ${fn}`), `${fn} exported`);
  }
  assert.doesNotMatch(service, /localStorage\.(getItem|setItem|removeItem)/, "no browser-local persistence in the service");
});

test("permission catalog mirrors the backend sixteen permissions", async () => {
  const service = await read("../src/services/adminUsers.js");
  const catalog = service.match(/export const ADMIN_PERMISSIONS = \[([\s\S]*?)\];/)[1];
  const values = [...catalog.matchAll(/"([a-z]+\.[a-z]+)"/g)].map((m) => m[1]);
  assert.deepEqual(values, [
    "catalog.read", "catalog.write",
    "orders.read", "orders.update",
    "discounts.read", "discounts.write",
    "banners.read", "banners.write",
    "media.read", "media.write",
    "settings.read", "settings.write",
    "customers.read", "customers.write",
    "suppliers.read", "suppliers.write",
  ]);
});

test("admin users route is registered under the protected admin layout", async () => {
  const app = await read("../src/App.jsx");
  assert.match(app, /import\("\.\/pages\/Admin\/AdminUsersPage"\)/);
  assert.match(app, /<Route path="users" element=\{<RequireRole role="Owner"><AdminUsersPage \/><\/RequireRole>\} \/>/);
  const adminPage = await read("../src/pages/Admin/AdminPage.jsx");
  assert.match(adminPage, /to="\/admin\/users"/);
});

test("admin users page offers Owner password reset with confirmation (PH02)", async () => {
  const page = await read("../src/pages/Admin/AdminUsersPage.jsx");
  assert.match(page, /handleResetPassword/);
  assert.match(page, /Reset password/);
  assert.match(page, /Passwords do not match\./);
});

test("admin users page confirms sensitive actions and surfaces loading/error/empty states", async () => {
  const page = await read("../src/pages/Admin/AdminUsersPage.jsx");
  assert.match(page, /window\.confirm\(/, "enable/disable and revoke confirm before acting");
  assert.match(page, /Loading admin users/, "loading state present");
  assert.match(page, /No admin users found\./, "empty state present");
  assert.match(page, /role="alert"/, "errors use alert role");
  assert.match(page, /role="status"/, "notices use status role");
  assert.doesNotMatch(page, /localStorage\.(getItem|setItem|removeItem)/, "no browser-local persistence in the page");
});
