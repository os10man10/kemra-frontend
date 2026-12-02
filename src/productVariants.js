// Variant selection compatible with the real Kemra.Api public catalog model.
//
// Kemra `ProductVariantDto`: { id, sku, price, compareAtPrice, options: ProductVariantOptionDto[] }.
// Our service adapter normalizes `options` to a key->value map `{ [groupKey]: value }`
// (original `ProductVariantOptionDto` preserved server-side; variant/option IDs preserved).
// Kemra does NOT return `stock`, `variantOptions`, or `isActive` on variants publicly.
// Nothing is invented: absent `variantOptions` are derived from real returned variant options;
// absent `stock` -> null (unknown), NOT 0-fabricated. No invented variants.

const sharedShoeColors = [
  { value: "black", label: "Black", swatch: "#242321" },
  { value: "white", label: "White", swatch: "#f7f4ed" },
  { value: "sand", label: "Sand", swatch: "#c7ad83" },
];

const sharedWatchColors = [
  { value: "gold", label: "Gold", swatch: "#c6a15b" },
  { value: "silver", label: "Silver", swatch: "#b9bdc0" },
  { value: "black", label: "Black", swatch: "#242321" },
];

// Legacy fallback ONLY used when the API returns no variantOptions and no real variants.
// Real Kemra data takes precedence. (Not admin-only data; not fabricating real products.)
export const variantOptionsByCategory = {
  "mens-shoes": [
    { key: "color", label: "Color", options: sharedShoeColors },
    { key: "size", label: "EU Size", options: [39, 40, 41, 42, 43, 44, 45].map((size) => ({ value: String(size), label: String(size) })) },
  ],
  "womens-shoes": [
    { key: "color", label: "Color", options: sharedShoeColors },
    { key: "size", label: "EU Size", options: [36, 37, 38, 39, 40, 41, 42].map((size) => ({ value: String(size), label: String(size) })) },
  ],
  fragrances: [{ key: "volume", label: "Size", options: ["30 ml", "50 ml", "100 ml"].map((size) => ({ value: size, label: size })) }],
  "mens-watches": [{ key: "color", label: "Color", options: sharedWatchColors }],
  "womens-watches": [{ key: "color", label: "Color", options: sharedWatchColors }],
};

function variantOptionsMap(variant) {
  const opts = variant?.options ?? variant?.Options;
  if (opts && !Array.isArray(opts) && typeof opts === "object") return opts; // already key->value
  if (Array.isArray(opts)) {
    const map = {};
    for (const o of opts) {
      const key = o?.GroupKey ?? o?.groupKey;
      const value = o?.Value ?? o?.value;
      if (key != null && value != null) map[String(key)] = String(value);
    }
    return map;
  }
  return {};
}

export function getProductVariantOptions(product) {
  // Real backend-derived variantOptions first; real variant groups; legacy category fallback last.
  if (Array.isArray(product?.variantOptions) && product.variantOptions.length) return product.variantOptions;
  if (Array.isArray(product?.variants) && product.variants.length) {
    const groups = new Map();
    for (const variant of product.variants) {
      const opts = variant?.options ?? variant?.Options ?? [];
      if (!Array.isArray(opts)) continue;
      for (const o of opts) {
        const key = o?.GroupKey ?? o?.groupKey ?? o?.key;
        if (key == null) continue;
        const value = o?.Value ?? o?.value;
        if (!groups.has(String(key))) groups.set(String(key), { key: String(key), label: o?.GroupLabel ?? o?.groupLabel ?? o?.label ?? String(key), options: new Map() });
        if (value != null && !groups.get(String(key)).options.has(String(value))) {
          groups.get(String(key)).options.set(String(value), { value: String(value), label: o?.Label ?? o?.label ?? String(value), swatch: o?.Swatch ?? o?.swatch ?? null });
        }
      }
    }
    if (groups.size) return [...groups.values()].map((g) => ({ key: g.key, label: g.label, options: [...g.options.values()] }));
  }
  return variantOptionsByCategory[product?.category] || variantOptionsByCategory[product?.categorySlug] || [];
}

export function getProductVariant(product, selectedOptions = {}) {
  if (!Array.isArray(product?.variants)) return null;
  return product.variants.find((variant) => {
    const vmap = variantOptionsMap(variant);
    const keys = Object.keys(vmap);
    return keys.every((key) => String(selectedOptions[key]) === String(vmap[key]))
      && keys.length === Object.keys(selectedOptions).length;
  }) || null;
}

export function getProductVariantInventory(product, selectedOptions = {}) {
  const variant = getProductVariant(product, selectedOptions);
  const productPrice = Number(product?.price) || 0;
  const productCompareAt = product?.compareAtPrice == null ? 0 : Number(product.compareAtPrice) || 0;
  if (variant) {
    const vstock = variant.stock == null ? null : Math.max(0, Number(variant.stock) || 0); // no invented stock
    return {
      price: Number(variant.price ?? product?.price) || 0,
      compareAtPrice: Number(variant.compareAtPrice ?? 0) || 0,
      stock: vstock,
      variantId: variant.id ?? variant.Id ?? null,
    };
  }
  if (Array.isArray(product?.variants) && product.variants.length > 0) {
    return { price: productPrice, compareAtPrice: productCompareAt, stock: 0, variantId: null };
  }
  return { price: productPrice, compareAtPrice: productCompareAt, stock: null, variantId: null }; // no public stock; don't fabricate
}
