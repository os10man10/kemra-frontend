// Deprecated local preview shim. Marketing collections are now backend-driven via
// src/services/adminCollections.js (Admin) and /api/v1/catalog/collections (public).
// Departments/categories are dynamic via /api/v1/catalog/categories.
// NO mock data, NO localStorage, NO hardcoded store categories.
export function getAdminCollections() {
  return [];
}

export function saveAdminCollections() {
  return true;
}
