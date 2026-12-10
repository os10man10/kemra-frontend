// Public storefront catalog service.
//
// Source of truth: the REAL Kemra.Api public catalog endpoints. NO dummyjson, NO silent
// mock/static fallback, NO fabricated products. A failed request surfaces a clean error
// (not an empty-as-success array, not stale data). Admin Dashboard localStorage preview is
// NOT consulted here; admin modules import applyAdminCatalogChanges separately (WP1).
//
// Kemra endpoints (inspected CatalogEndpoints / CatalogDtos; camelCase JSON):
//   GET {base}/api/v1/catalog/categories                 -> CategoryListItemDto[]
//   GET {base}/api/v1/catalog/products                   -> ProductListResponseDto
//   GET {base}/api/v1/catalog/products/{id}              -> ProductDetailDto | 404
//
// Only supported query params are sent: search, categorySlug, collectionSlug, audienceCode, page, pageSize.

import { KEMRA_CATALOG_PREFIX, resolveProductsApiBaseUrl, ProductsApiConfigError } from "./productsApiBaseUrl.js";

const __env = import.meta.env ?? {};
const API_BASE_URL = resolveProductsApiBaseUrl(__env.VITE_API_BASE_URL, { prod: __env.PROD === true });
const CATALOG_BASE = `${API_BASE_URL}${KEMRA_CATALOG_PREFIX}`;

// Backend publication contract. Public catalog already returns only published + visible + sellable;
// NO active/unlisted assumptions (those are admin-only legacy; see WP1). Preserve as-is.
export const PUBLIC_PUBLICATION_STATUS = "published";

export class CatalogRequestError extends Error {
  constructor(message, { status = null, cause = null } = {}) {
    super(message);
    this.name = "CatalogRequestError";
    this.status = status;
    if (cause) this.cause = cause;
  }
}
export class ProductNotFoundError extends CatalogRequestError {
  constructor(id) {
    super("This product is not part of the Kemra collection.", { status: 404 });
    this.name = "ProductNotFoundError";
    this.productId = id;
  }
}

// ---------- URL ----------
function buildUrl(path, params = {}) {
  // relative or absolute; CATALOG_BASE already has no trailing slash; no duplicated /api/v1.
  const final = `${CATALOG_BASE}${path}`;
  const qs = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value === undefined || value === null || value === "") continue;
    qs.set(key, String(value));
  }
  const query = qs.toString();
  return query ? `${final}?${query}` : final;
}

async function requestCatalog(path, { signal, params } = {}) {
  let response;
  try {
    response = await fetch(buildUrl(path, params), {
      signal,
      headers: { Accept: "application/json" },
      credentials: "same-origin",
    });
  } catch (error) {
    if (error?.name === "AbortError") throw error;
    throw new CatalogRequestError("The KEMRA catalog service is unavailable. Please try again.", { cause: error });
  }
  if (!response.ok) {
    const err = new CatalogRequestError("The KEMRA catalog request failed. Please try again.", { status: response.status });
    err.status = response.status;
    throw err;
  }
  try {
    return await response.json();
  } catch (error) {
    throw new CatalogRequestError("The KEMRA catalog returned an unreadable response.", { cause: error });
  }
}

// ---------- adapters (backend DTO -> stable storefront shape; no invented fields/IDs) ----------
function strOrNull(v) { return typeof v === "string" && v.length > 0 ? v : null; }
function numOrNull(v) { const n = Number(v); return Number.isFinite(n) ? n : null; }

function optionMapFromKemra(options) {
  // ProductVariantOptionDto[] -> { groupKey: value }
  const map = {};
  if (Array.isArray(options)) {
    for (const o of options) {
      const key = o?.GroupKey ?? o?.groupKey;
      const value = o?.Value ?? o?.value;
      if (key != null && value != null) map[String(key)] = String(value);
    }
  } else if (options && typeof options === "object") {
    for (const [k, v] of Object.entries(options)) map[k] = v == null ? "" : String(v);
  }
  return map;
}

function variantGroupsFromKemra(product) {
  const groups = new Map();
  const variants = Array.isArray(product?.Variants ?? product?.variants) ? (product.Variants ?? product.variants) : [];
  for (const variant of variants) {
    const opts = variant?.Options ?? variant?.options ?? [];
    if (!Array.isArray(opts)) continue;
    for (const o of opts) {
      const key = o?.GroupKey ?? o?.groupKey;
      if (key == null) continue;
      const groupKey = String(key);
      if (!groups.has(groupKey)) {
        groups.set(groupKey, { key: groupKey, label: o?.GroupLabel ?? o?.groupLabel ?? groupKey, options: new Map() });
      }
      const value = o?.Value ?? o?.value;
      if (value == null) continue;
      const valKey = String(value);
      if (!groups.get(groupKey).options.has(valKey)) {
        groups.get(groupKey).options.set(valKey, { value: valKey, label: o?.Label ?? o?.label ?? valKey, swatch: o?.Swatch ?? o?.swatch ?? null });
      }
    }
  }
  return [...groups.values()].map((g) => ({ key: g.key, label: g.label, options: [...g.options.values()] }));
}

// Resolve internal /api/v1/media/content references against the API origin; leave absolute http(s) untouched.
function resolveMediaUrl(u) {
  if (typeof u !== "string" || u.length === 0) return u;
  if (u.startsWith("/api/v1/media/content/") || u.startsWith("/api/v1/")) return `${API_BASE_URL}${u}`;
  return u;
}

function imagesFromKemra(p) {
  const imgs = p?.Images ?? p?.images ?? [];
  const urls = [];
  if (Array.isArray(imgs)) {
    for (const im of imgs) {
      const u = im?.Url ?? im?.url ?? (typeof im === "string" ? im : null);
      if (u) urls.push(resolveMediaUrl(u));
    }
  }
  return urls;
}

function imageEntriesFromKemra(p) {
  const imgs = p?.Images ?? p?.images ?? [];
  if (!Array.isArray(imgs)) return [];
  return imgs
    .map((im) => ({ url: resolveMediaUrl(im?.Url ?? im?.url ?? (typeof im === "string" ? im : null)), altText: im?.AltText ?? im?.altText ?? null }))
    .filter((im) => im.url);
}

function adaptVariant(v) {
  return {
    id: v?.Id ?? v?.id,                    // preserve variant ID exactly
    sku: strOrNull(v?.Sku ?? v?.sku),
    barcode: strOrNull(v?.Barcode ?? v?.barcode),
    price: numOrNull(v?.Price ?? v?.price) ?? 0,
    compareAtPrice: numOrNull(v?.CompareAtPrice ?? v?.compareAtPrice),
    options: optionMapFromKemra(v?.Options ?? v?.options), // key-value for existing productVariants.js
    // Kemra public API does NOT return stock/inventory; do NOT invent it. null = unknown.
    stock: numOrNull(v?.Stock ?? v?.stock),
    isActive: v?.IsActive ?? v?.isActive ?? true,
  };
}

export function adaptProductListItem(p) {
  const price = p?.Price ?? p?.price ?? {};
  const min = numOrNull(price?.Min ?? price?.min ?? p?.price) ?? 0;
  const max = numOrNull(price?.Max ?? price?.max ?? p?.price) ?? min;
  const imageUrl = strOrNull(resolveMediaUrl(p?.ImageUrl ?? p?.imageUrl ?? (Array.isArray(p?.images) ? p.images[0]?.url ?? p.images[0] : null) ?? p?.thumbnail));
  const categorySlug = p?.CategorySlug ?? p?.categorySlug ?? p?.category ?? null;
  const audienceCode = p?.AudienceCode ?? p?.audienceCode ?? p?.audience ?? null;
  return {
    id: p?.Id ?? p?.id,                    // preserve product ID exactly
    slug: strOrNull(p?.Slug ?? p?.slug),
    title: p?.Title ?? p?.title ?? "",
    name: p?.Title ?? p?.title ?? "",
    brand: strOrNull(p?.Brand ?? p?.brand),
    description: p?.Description ?? p?.description ?? null,
    categorySlug, categoryName: p?.CategoryName ?? p?.categoryName ?? null,
    category: categorySlug, storeCollection: categorySlug,
    audience: audienceCode, audienceCode,
    publicationStatus: p?.PublicationStatus ?? p?.publicationStatus ?? PUBLIC_PUBLICATION_STATUS,
    price: min, priceMax: max, compareAtPrice: numOrNull(p?.CompareAtPrice ?? p?.compareAtPrice),
    thumbnail: imageUrl, imageUrl,
    images: imageUrl ? [imageUrl] : [],
    stock: numOrNull(p?.Stock ?? p?.stock),  // backend does not expose stock; null = unknown
    isComingSoon: p?.IsComingSoon ?? p?.isComingSoon ?? false, imageAltText: p?.ImageAltText ?? p?.imageAltText ?? null,
  };
}

export function adaptProductDetail(p) {
  const images = imagesFromKemra(p);
  const variantsRaw = Array.isArray(p?.Variants ?? p?.variants) ? (p.Variants ?? p.variants) : [];
  const variants = variantsRaw.map(adaptVariant);
  const price = p?.Price ?? p?.price ?? {};
  const min = numOrNull(price?.Min ?? price?.min ?? p?.price) ?? (variants.length ? Math.min(...variants.map((v) => v.price)) : 0);
  const max = numOrNull(price?.Max ?? price?.max ?? p?.price) ?? (variants.length ? Math.max(...variants.map((v) => v.price)) : min);
  const categorySlug = p?.Category?.Slug ?? p?.category?.slug ?? p?.categorySlug ?? p?.category ?? null;
  const categoryName = p?.Category?.Name ?? p?.category?.name ?? p?.categoryName ?? null;
  const audienceCode = p?.Audience?.Code ?? p?.audience?.code ?? p?.audienceCode ?? p?.audience ?? null;
  return {
    id: p?.Id ?? p?.id,
    slug: strOrNull(p?.Slug ?? p?.slug),
    title: p?.Title ?? p?.title ?? "",
    name: p?.Title ?? p?.title ?? "",
    brand: strOrNull(p?.Brand ?? p?.brand),
    description: p?.Description ?? p?.description ?? null,
    categorySlug, categoryName, category: categorySlug, storeCollection: categorySlug,
    audience: audienceCode, audienceCode,
    audienceLabel: p?.Audience?.Label ?? p?.audience?.label ?? null,
    publicationStatus: p?.PublicationStatus ?? p?.publicationStatus ?? PUBLIC_PUBLICATION_STATUS,
    price: min, priceMax: max, compareAtPrice: numOrNull(p?.CompareAtPrice ?? p?.compareAtPrice),
    thumbnail: images[0] ?? null, imageUrl: images[0] ?? null,
    images,                                 // string[] of real image URLs; [] if none (no fabricated image)
    imageEntries: imageEntriesFromKemra(p),      // {url, altText} per image when available
    variants,                               // real ProductVariantDto; no invented variants; no stock invented
    variantOptions: variantGroupsFromKemra(p), // derived from real returned variant options
    stock: numOrNull(p?.Stock ?? p?.stock),  // backend does not expose stock; null = unknown
  };
}

export function adaptCategory(c) {
  return {
    id: c?.Id ?? c?.id,
    slug: c?.Slug ?? c?.slug ?? "",
    name: c?.Name ?? c?.name ?? "",
    description: c?.Description ?? c?.description ?? "",
    position: numOrNull(c?.Position ?? c?.position) ?? 0,
    isComingSoon: c?.IsComingSoon ?? c?.isComingSoon ?? false,
    showOnHome: c?.ShowOnHome ?? c?.showOnHome ?? true,
    parentId: c?.ParentId ?? c?.parentId ?? null,
    children: [],
    imageMediaAssetId: c?.ImageMediaAssetId ?? c?.imageMediaAssetId ?? null,
    imageUrl: resolveMediaUrl(c?.ImageUrl ?? c?.imageUrl) ?? null,
    // Kemra returns only visible categories (IsVisible not returned); not fabricated.
  };
}

// ---------- API ----------
export async function getProducts({ limit = 0, page = 1, pageSize, signal } = {}) {
  const size = limit > 0 ? limit : (pageSize ?? (limit === 0 ? undefined : undefined));
  const data = await requestCatalog("/products", {
    signal,
    params: { page, pageSize: size, ...(limit > 0 ? { pageSize: limit } : {}) },
  });
  const items = Array.isArray(data?.Items ?? data?.items) ? (data.Items ?? data.items) : (Array.isArray(data) ? data : []);
  const products = items.map(adaptProductListItem);
  // Kemra returns only published+visible; includeUnpublished is retained for caller compatibility, NOT used to fabricate.
  return limit > 0 ? products.slice(0, limit) : products;
}

const ALL_PRODUCTS_PAGE_SIZE = 50;

// Fetch every page (size 50) until the server-reported TotalPages, in
// server order (the backend pages disjoint slices, so concatenation has
// no duplicates or gaps). Used only by explicit limit:0 callers; an
// aborted signal or a failed page request stops the loop by propagating.
async function fetchAllProductPages(params, signal) {
  const products = [];
  let page = 1;
  let totalPages = 1;
  let total = 0;
  while (page <= totalPages) {
    const data = await requestCatalog("/products", {
      signal,
      params: { ...params, page, pageSize: ALL_PRODUCTS_PAGE_SIZE },
    });
    const items = Array.isArray(data?.Items ?? data?.items) ? (data.Items ?? data.items) : (Array.isArray(data) ? data : []);
    products.push(...items.map(adaptProductListItem));
    total = numOrNull(data?.Total ?? data?.total) ?? total;
    totalPages = numOrNull(data?.TotalPages ?? data?.totalPages) ?? page;
    page += 1;
  }
  return { products, total: total || products.length, totalPages };
}

export async function getProductsByCategory(category, { audience, limit, page, pageSize, collectionSlug, signal } = {}) {
  if (limit === 0) {
    const { products } = await fetchAllProductPages(
      { categorySlug: category, collectionSlug, audienceCode: audience || undefined },
      signal,
    );
    return products;
  }
  const data = await requestCatalog("/products", {
    signal,
    params: {
      categorySlug: category,
      collectionSlug,
      audienceCode: audience || undefined, // actual backend param; NOT invented
      page, pageSize: pageSize ?? (limit && limit > 0 ? limit : undefined),
      ...(limit > 0 ? { pageSize: limit } : {}),
    },
  });
  const items = Array.isArray(data?.Items ?? data?.items) ? (data.Items ?? data.items) : (Array.isArray(data) ? data : []);
  let products = items.map(adaptProductListItem);
  return limit > 0 ? products.slice(0, limit) : products;
}

export async function searchProducts(query, { limit, page, pageSize, categorySlug, collectionSlug, audienceCode, signal } = {}) {
  if (limit === 0) {
    const { products, total, totalPages } = await fetchAllProductPages(
      { search: query.trim(), categorySlug, collectionSlug, audienceCode },
      signal,
    );
    return { products, total, page: 1, pageSize: ALL_PRODUCTS_PAGE_SIZE, totalPages };
  }
  const data = await requestCatalog("/products", {
    signal,
    params: { search: query.trim(), categorySlug, collectionSlug, audienceCode, page, pageSize },
  });
  const items = Array.isArray(data?.Items ?? data?.items) ? (data.Items ?? data.items) : (Array.isArray(data) ? data : []);
  let products = items.map(adaptProductListItem);
  const total = numOrNull(data?.Total ?? data?.total) ?? products.length;
  if (limit > 0) products = products.slice(0, limit);
  return { products, total, page: data?.Page ?? data?.page ?? null, pageSize: data?.PageSize ?? data?.pageSize ?? null, totalPages: data?.TotalPages ?? data?.totalPages ?? null };
}

export async function getProduct(id, { signal } = {}) {
  try {
    const data = await requestCatalog(`/products/${encodeURIComponent(String(id))}`, { signal });
    return adaptProductDetail(data);
  } catch (error) {
    if (error?.name === "AbortError") throw error;
    if (error instanceof CatalogRequestError && error.status === 404) throw new ProductNotFoundError(id);
    throw error;
  }
}

export async function getProductCategories({ signal } = {}) {
  const data = await requestCatalog("/categories", { signal });
  const items = Array.isArray(data) ? data : (Array.isArray(data?.items) ? data.items : []);
  const list = items.map(adaptCategory).filter((c) => c.slug);
  // Ordered flat list with parentId + nested children built from ParentId. Backward compatible.
  const byId = new Map(list.map((c) => [String(c.id), c]));
  for (const cat of list) cat.children = [];
  for (const cat of list) {
    if (cat.parentId != null && byId.has(String(cat.parentId))) byId.get(String(cat.parentId)).children.push(cat);
  }
  list.sort((a, b) => (a.position ?? 0) - (b.position ?? 0) || a.slug.localeCompare(b.slug));
  for (const cat of list) cat.children.sort((a, b) => (a.position ?? 0) - (b.position ?? 0) || a.slug.localeCompare(b.slug));
  return list;
}

export function adaptCollection(c) {
  return {
    id: numOrNull(c?.Id ?? c?.id),
    slug: strOrNull(c?.Slug ?? c?.slug),
    name: strOrNull(c?.Name ?? c?.name),
    description: strOrNull(c?.Description ?? c?.description),
    position: numOrNull(c?.Position ?? c?.position) ?? 0,
    homeEnabled: Boolean(c?.HomeEnabled ?? c?.homeEnabled),
    navigationEnabled: Boolean(c?.NavigationEnabled ?? c?.navigationEnabled),
    imageMediaAssetId: c?.ImageMediaAssetId ?? c?.imageMediaAssetId ?? null,
    imageUrl: resolveMediaUrl(c?.ImageUrl ?? c?.imageUrl) ?? null,
    productCount: numOrNull(c?.ProductCount ?? c?.productCount) ?? 0,
  };
}

export async function getProductCollections({ signal } = {}) {
  const data = await requestCatalog("/collections", { signal });
  const items = Array.isArray(data) ? data : (Array.isArray(data?.items) ? data.items : []);
  return items.map(adaptCollection).filter((c) => c.slug);
}

export async function getProductsByCollection(collectionSlug, { signal } = {}) {
  const { products } = await fetchAllProductPages({ collectionSlug }, signal);
  return products;
}

// Convenience: top-level main departments (no parent) with nested children.
export async function getProductCategoryTree({ signal } = {}) {
  const list = await getProductCategories({ signal });
  return list.filter((c) => c.parentId == null || !list.some((o) => String(o.id) === String(c.parentId)));
}

export { ProductsApiConfigError };
