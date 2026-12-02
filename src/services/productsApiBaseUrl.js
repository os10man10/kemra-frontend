// Single source of truth for the KEMRA API base URL used by the PUBLIC storefront.
// No dummyjson, no silent mock/static fallback, no hardcoded production domain.
//
// Development: leave VITE_API_BASE_URL unset/empty to use same-origin + Vite proxy
// (vite.config.js proxies /api -> http://127.0.0.1:5080). KEMRA endpoints are appended
// under '/api/v1/catalog'; the base must NOT already include '/api' or '/api/v1'.
// Production build: VITE_API_BASE_URL MUST be set to an HTTPS KEMRA API origin (no localhost).
// No secrets/credentials are placed in frontend env; this is a public API origin only.

const LOCAL_HOSTS = new Set(["localhost", "127.0.0.1", "::1", "[::1]"]);
const KEMRA_PREFIXES = ["/api/v1", "/api"];
const DEV_FALLBACK = ""; // same-origin; Vite dev proxy forwards /api -> Kemra.Api

export class ProductsApiConfigError extends Error {
  constructor(message) {
    super(message);
    this.name = "ProductsApiConfigError";
  }
}

function stripTrailingSlashes(value) {
  return String(value || "").replace(/\/+$/, "");
}

function assertNoDuplicatedKemraPrefix(base) {
  const lower = base.toLowerCase().replace(/\/+$/, "");
  for (const prefix of KEMRA_PREFIXES) {
    if (lower === prefix || lower.endsWith(prefix)) {
      throw new ProductsApiConfigError(
        `VITE_API_BASE_URL must not include '${prefix}'. Set only the API origin; KEMRA appends /api/v1/catalog.`
      );
    }
  }
}

/**
 * @param {string|undefined|null} rawValue  VITE_API_BASE_URL
 * @param {{prod?: boolean}} [options]
 * @returns {string} normalized base (no trailing slash)
 */
export function resolveProductsApiBaseUrl(rawValue, { prod = false } = {}) {
  const trimmed = stripTrailingSlashes(rawValue == null ? "" : rawValue.trim());

  if (trimmed === "") {
    if (prod) {
      throw new ProductsApiConfigError(
        "VITE_API_BASE_URL is required for production builds. Set it to an HTTPS KEMRA API origin (no secrets). There is no dummyjson or mock fallback."
      );
    }
    return DEV_FALLBACK;
  }

  if (/dummyjson\.com/i.test(trimmed)) {
    throw new ProductsApiConfigError("dummyjson is not a KEMRA backend; configure VITE_API_BASE_URL to your Kemra.Api origin.");
  }
  assertNoDuplicatedKemraPrefix(trimmed);

  if (/^https?:\/\//i.test(trimmed)) {
    let url;
    try {
      url = new URL(trimmed);
    } catch {
      throw new ProductsApiConfigError(`VITE_API_BASE_URL is not a valid URL: '${trimmed}'.`);
    }
    const isLocalHost = LOCAL_HOSTS.has(url.hostname);
    if (url.protocol === "http:") {
      if (prod || !isLocalHost) {
        throw new ProductsApiConfigError(
          "VITE_API_BASE_URL must use HTTPS; HTTP is allowed only for localhost/loopback during development. No insecure production fallback."
        );
      }
    }
    if (url.protocol !== "http:" && url.protocol !== "https:") {
      throw new ProductsApiConfigError("VITE_API_BASE_URL must use http or https.");
    }
    return stripTrailingSlashes(url.toString());
  }

  // Bare host without scheme — require explicit scheme. No silent guessing.
  throw new ProductsApiConfigError(
    `VITE_API_BASE_URL must include http(s):// or be empty for the dev Vite proxy. Got '${trimmed}'.`
  );
}

export const KEMRA_CATALOG_PREFIX = "/api/v1/catalog";
