import { safeLocalStorageGetItem, safeLocalStorageSetItem, safeThumbnail } from "../../storageSafety";

const ADMIN_CATALOG_KEY = "kemra-admin-demo-catalog";
let serverLowStockThreshold = 4;

export function getLowStockThreshold() {
  return Number.isInteger(serverLowStockThreshold) && serverLowStockThreshold >= 1 ? serverLowStockThreshold : 4;
}

export function setLowStockThreshold(value) {
  const threshold = Number(value);
  serverLowStockThreshold = Number.isInteger(threshold) && threshold >= 1 && threshold <= 999 ? threshold : 4;
}

function inventoryCount(value) {
  if (value === null || value === undefined || String(value).trim() === "") return null;
  const count = Number(value);
  return Number.isFinite(count) && count >= 0 ? count : null;
}

export function getLowStockVariants(product) {
  const threshold = getLowStockThreshold();
  return (Array.isArray(product?.variants) ? product.variants : []).filter((variant) => {
    const stock = inventoryCount(variant.stock);
    return stock !== null && stock > 0 && stock <= threshold;
  });
}

export function getOutOfStockVariants(product) {
  return (Array.isArray(product?.variants) ? product.variants : []).filter((variant) => inventoryCount(variant.stock) === 0);
}

export function isProductLowStock(product) {
  const threshold = getLowStockThreshold();
  const variants = Array.isArray(product?.variants) ? product.variants : [];
  if (variants.length) return getLowStockVariants(product).length > 0;
  const stock = inventoryCount(product?.stock);
  return stock !== null && stock > 0 && stock <= threshold;
}

export function isProductOutOfStock(product) {
  const variants = Array.isArray(product?.variants) ? product.variants : [];
  if (variants.length) {
    const stocks = variants.map((variant) => inventoryCount(variant.stock));
    return stocks.length > 0 && stocks.every((stock) => stock === 0);
  }
  return inventoryCount(product?.stock) === 0;
}

export function getLowStockVariantLabel(variant) {
  const options = Object.values(variant.options || {})
    .map((value) => String(value).trim())
    .filter(Boolean);
  return `${options.join(" / ") || "Option"} (${inventoryCount(variant.stock)})`;
}

function emptyCatalog() {
  return { created: [], updated: {}, deleted: [], inventoryHistory: [] };
}

function stripUnsafeProductImages(product) {
  if (!product || typeof product !== "object") return product;
  const safeImages = Array.isArray(product.images)
    ? product.images.map((image) => safeThumbnail(typeof image === "string" ? image : image?.url ?? image?.thumbnail)).filter(Boolean)
    : product.images;
  return {
    ...product,
    ...(product.thumbnail != null ? { thumbnail: safeThumbnail(product.thumbnail) ?? "" } : {}),
    ...(product.image != null ? { image: safeThumbnail(product.image) ?? "" } : {}),
    ...(product.imageUrl != null ? { imageUrl: safeThumbnail(product.imageUrl) ?? "" } : {}),
    ...(product.images != null ? { images: safeImages } : {}),
  };
}

function readCatalog() {
  try {
    const rawCatalog = safeLocalStorageGetItem(ADMIN_CATALOG_KEY);
    const rawParsed = rawCatalog ? JSON.parse(rawCatalog) : emptyCatalog();
    const parsedCatalog = rawParsed && typeof rawParsed === "object" && !Array.isArray(rawParsed) ? rawParsed : emptyCatalog();
    return {
      created: Array.isArray(parsedCatalog.created) ? parsedCatalog.created.map(stripUnsafeProductImages) : [],
      updated: parsedCatalog.updated && typeof parsedCatalog.updated === "object"
        ? Object.fromEntries(Object.entries(parsedCatalog.updated).map(([id, product]) => [id, stripUnsafeProductImages(product)]))
        : {},
      deleted: Array.isArray(parsedCatalog.deleted) ? parsedCatalog.deleted.map(String) : [],
      inventoryHistory: Array.isArray(parsedCatalog.inventoryHistory) ? parsedCatalog.inventoryHistory : [],
    };
  } catch {
    return emptyCatalog();
  }
}

function writeCatalog(catalog) {
  const serializable = {
    ...catalog,
    created: Array.isArray(catalog.created) ? catalog.created.map(stripUnsafeProductImages) : [],
    updated: catalog.updated && typeof catalog.updated === "object"
      ? Object.fromEntries(Object.entries(catalog.updated).map(([id, product]) => [id, stripUnsafeProductImages(product)]))
      : {},
  };
  const result = safeLocalStorageSetItem(ADMIN_CATALOG_KEY, JSON.stringify(serializable));
  if (result.ok) return true;
  // QuotaExceededError is surfaced to admin UI as a clear saved-or-not error, never swallowed.
  if (result.quotaExceeded) throw new Error(result.message);
  return false;
}

export function getAdminCatalogChanges() {
  return readCatalog();
}

export function getInventoryHistory() {
  return readCatalog().inventoryHistory;
}

function optionIdentity(variant) {
  return Object.entries(variant?.options || {})
    .sort(([left], [right]) => left.localeCompare(right))
    .map(([key, value]) => `${key}:${String(value).trim()}`)
    .join("|") || "All product inventory";
}

function makeInventoryHistory(previousProduct, nextProduct, inventoryReason = "", inventoryNote = "") {
  const hasVariantStock = Array.isArray(previousProduct?.variants) && previousProduct.variants.length > 0
    && Array.isArray(nextProduct.variants) && nextProduct.variants.length > 0;
  const changes = [];

  if (hasVariantStock) {
    const previousVariants = new Map(previousProduct.variants.map((variant) => [optionIdentity(variant), variant]));
    const nextVariants = new Map(nextProduct.variants.map((variant) => [optionIdentity(variant), variant]));
    const identities = new Set([...previousVariants.keys(), ...nextVariants.keys()]);

    identities.forEach((identity) => {
      const previousStock = Number(previousVariants.get(identity)?.stock ?? 0);
      const nextStock = Number(nextVariants.get(identity)?.stock ?? 0);
      if (previousStock !== nextStock) changes.push({ option: identity, previousStock, nextStock });
    });
  } else if (previousProduct) {
    const previousStock = Number(previousProduct.stock) || 0;
    const nextStock = Number(nextProduct.stock) || 0;
    if (previousStock !== nextStock) changes.push({ option: "Default inventory", previousStock, nextStock });
  } else {
    const nextVariants = Array.isArray(nextProduct.variants) ? nextProduct.variants : [];
    if (nextVariants.length) {
      nextVariants.forEach((variant) => {
        const nextStock = Number(variant.stock) || 0;
        if (nextStock > 0) changes.push({ option: optionIdentity(variant), previousStock: 0, nextStock });
      });
    } else if (Number(nextProduct.stock) > 0) {
      changes.push({ option: "Default inventory", previousStock: 0, nextStock: Number(nextProduct.stock) });
    }
  }

  if (changes.length > 0 && previousProduct && !inventoryReason) {
    throw new Error("Choose a reason for the inventory change.");
  }

  const normalizedNote = String(inventoryNote || "").trim();
  if (changes.length > 0 && inventoryReason === "Other" && !normalizedNote) {
    throw new Error("Add a short note to explain the inventory change.");
  }

  const createdAt = new Date().toISOString();
  return changes.map((change) => ({
    id: `${nextProduct.id}-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`,
    productId: String(nextProduct.id),
    productTitle: nextProduct.title,
    ...change,
    change: change.nextStock - change.previousStock,
    reason: inventoryReason || "Initial stock",
    note: normalizedNote,
    createdAt,
  }));
}

export function adjustAdminInventory({ product, variantId = null, quantity, reason = "", note = "" }) {
  const nextQuantity = Number(quantity);
  if (!Number.isInteger(nextQuantity) || nextQuantity < 0) {
    throw new Error("Quantity must be a whole number of pieces, zero or higher.");
  }
  if (!String(reason).trim()) throw new Error("Choose a reason for the inventory change.");

  let nextProduct;
  if (variantId != null) {
    if (!Array.isArray(product.variants)) throw new Error("This product option could not be found.");
    let foundVariant = false;
    const variants = product.variants.map((variant) => {
      if (String(variant.id) !== String(variantId)) return variant;
      foundVariant = true;
      return { ...variant, stock: nextQuantity };
    });
    if (!foundVariant) throw new Error("This product option could not be found.");
    nextProduct = {
      ...product,
      variants,
      stock: variants.reduce((total, variant) => total + (Number(variant.stock) || 0), 0),
    };
  } else {
    nextProduct = { ...product, stock: nextQuantity };
  }

  return saveAdminProduct(nextProduct, {
    previousProduct: product,
    inventoryReason: String(reason).trim(),
    inventoryNote: String(note).trim(),
  });
}

export function applyAdminInventoryChanges(changes) {
  const list = Array.isArray(changes) ? changes : [];

  // 1. Validate every change before writing anything.
  const validated = list.map((change) => {
    const nextQuantity = Number(change.quantity);
    if (!Number.isInteger(nextQuantity) || nextQuantity < 0) {
      throw new Error("Quantity must be a whole number of pieces, zero or higher.");
    }
    const reason = String(change.reason || "").trim();
    if (!reason) throw new Error("Choose a reason for the inventory change.");
    const note = String(change.note || "").trim();
    if (reason === "Other" && !note) throw new Error("Add a short note to explain the inventory change.");
    const product = change.product;
    if (!product) throw new Error("The product is no longer available. Reload inventory and try again.");
    if (change.variantId != null) {
      const variants = Array.isArray(product.variants) ? product.variants : [];
      if (!variants.some((variant) => String(variant?.id) === String(change.variantId))) {
        throw new Error("This product option could not be found.");
      }
    }
    return { product, variantId: change.variantId, quantity: nextQuantity, reason, note };
  });

  // 2. Apply changes in memory so several options of one product accumulate
  //    on top of each other instead of the last one overwriting the first.
  const evolving = new Map();
  const historyEntries = [];
  const applied = validated.map((change) => {
    const previousProduct = evolving.get(String(change.product.id)) || change.product;
    let nextProduct;
    if (change.variantId != null) {
      const variants = Array.isArray(previousProduct.variants) ? previousProduct.variants : [];
      const nextVariants = variants.map((variant) => (String(variant.id) === String(change.variantId) ? { ...variant, stock: change.quantity } : variant));
      nextProduct = {
        ...previousProduct,
        variants: nextVariants,
        stock: nextVariants.reduce((total, variant) => total + (Number(variant.stock) || 0), 0),
      };
    } else {
      nextProduct = { ...previousProduct, stock: change.quantity };
    }
    evolving.set(String(nextProduct.id), nextProduct);
    historyEntries.push(...makeInventoryHistory(previousProduct, nextProduct, change.reason, change.note));
    return nextProduct;
  });

  // 3. Write the catalog once for the whole batch.
  const catalog = readCatalog();
  catalog.inventoryHistory = [...historyEntries, ...catalog.inventoryHistory].slice(0, 300);
  applied.forEach((newProduct) => {
    const id = String(newProduct.id);
    if (id.startsWith("kemra-")) {
      catalog.created = catalog.created.map((item) => (String(item.id) === id ? newProduct : item));
      if (!catalog.created.some((item) => String(item.id) === id)) catalog.created.push(newProduct);
    } else {
      catalog.updated[id] = newProduct;
    }
    catalog.deleted = catalog.deleted.filter((item) => item !== id);
  });
  if (!writeCatalog(catalog)) {
    throw new Error("The browser could not save these inventory changes.");
  }
  return applied.length;
}

export function saveAdminProduct(product, { previousProduct = null, inventoryReason = "", inventoryNote = "" } = {}) {
  const catalog = readCatalog();
  const stock = Number(product.stock);
  if (!Number.isInteger(stock) || stock < 0) {
    throw new Error("Stock must be a whole number of pieces.");
  }
  const images = (Array.isArray(product.images) ? product.images : [product.thumbnail])
    .map((image) => safeThumbnail(String(image || "").trim()) ?? "")
    .filter(Boolean);
  const thumbnail = images[0] || safeThumbnail(String(product.thumbnail || "").trim()) || "";
  const variants = Array.isArray(product.variants)
    ? product.variants.map((variant) => ({
      ...variant,
      compareAtPrice: variant.compareAtPrice == null || variant.compareAtPrice === "" ? null : Number(variant.compareAtPrice),
      costPerItem: variant.costPerItem == null || variant.costPerItem === "" ? null : Number(variant.costPerItem),
      sku: String(variant.sku || "").trim(),
      barcode: String(variant.barcode || "").trim(),
    }))
    : product.variants;
  const normalizedProduct = {
    ...product,
    id: String(product.id),
    price: Number(product.price),
    stock,
    publicationStatus: ["draft", "active", "unlisted", "archived"].includes(product.publicationStatus)
      ? product.publicationStatus
      : "active",
    thumbnail,
    images,
    sku: String(product.sku || "").trim(),
    barcode: String(product.barcode || "").trim(),
    compareAtPrice: product.compareAtPrice == null || product.compareAtPrice === "" ? null : Number(product.compareAtPrice),
    costPerItem: product.costPerItem == null || product.costPerItem === "" ? null : Number(product.costPerItem),
    tags: [...new Set((Array.isArray(product.tags) ? product.tags : [])
      .map((tag) => String(tag || "").trim())
      .filter((tag) => tag && tag.length <= 255))].slice(0, 250),
    ...(variants ? { variants } : {}),
    availabilityStatus: Number(product.stock) > 0 ? "In Stock" : "Out of Stock",
  };

  const inventoryChanges = makeInventoryHistory(previousProduct, normalizedProduct, inventoryReason, inventoryNote);
  catalog.inventoryHistory = [...inventoryChanges, ...catalog.inventoryHistory].slice(0, 300);

  if (String(product.id).startsWith("kemra-")) {
    catalog.created = catalog.created.map((item) =>
      String(item.id) === normalizedProduct.id ? normalizedProduct : item
    );
    if (!catalog.created.some((item) => String(item.id) === normalizedProduct.id)) {
      catalog.created.push(normalizedProduct);
    }
  } else {
    catalog.updated[normalizedProduct.id] = normalizedProduct;
  }

  catalog.deleted = catalog.deleted.filter((id) => id !== normalizedProduct.id);
  if (!writeCatalog(catalog)) throw new Error("The browser could not save this demo product.");
  return normalizedProduct;
}

export function saveAdminProductsBulk(updates) {
  const catalog = readCatalog();
  const normalizedUpdates = updates.map((update) => {
    const id = String(update.id || "");
    const variants = Array.isArray(update.variants) ? update.variants.map((variant) => {
      const variantPrice = Number(variant.price);
      if (!Number.isFinite(variantPrice) || variantPrice < 0) throw new Error("Enter a valid non-negative price for every product option.");
      return { ...variant, price: variantPrice };
    }) : [];
    const price = variants.length ? Math.min(...variants.map((variant) => variant.price)) : Number(update.price);
    const publicationStatus = update.publicationStatus;
    const tags = [...new Set((Array.isArray(update.tags) ? update.tags : [])
      .map((tag) => String(tag || "").trim())
      .filter((tag) => tag && tag.length <= 255))].slice(0, 250);

    if (!id) throw new Error("Every selected product must have an ID.");
    if (!Number.isFinite(price) || price < 0) throw new Error("Enter a valid non-negative price for every product.");
    if (!["draft", "active", "unlisted", "archived"].includes(publicationStatus)) {
      throw new Error("Choose a valid status for every product.");
    }

    return { id, price, variants, publicationStatus, tags };
  });

  const createdIds = new Set(catalog.created.map((product) => String(product.id)));
  normalizedUpdates.forEach((update) => {
    const productPatch = {
      id: update.id,
      price: update.price,
      publicationStatus: update.publicationStatus,
      tags: update.tags,
      ...(update.variants.length ? { variants: update.variants } : {}),
    };
    if (createdIds.has(update.id)) {
      catalog.created = catalog.created.map((product) => String(product.id) === update.id
        ? { ...product, ...productPatch }
        : product);
    } else {
      catalog.updated[update.id] = { ...catalog.updated[update.id], ...productPatch };
    }
  });

  if (!writeCatalog(catalog)) throw new Error("The browser could not save these demo product changes.");
  return normalizedUpdates.length;
}

export function createAdminProduct(product) {
  const id = `kemra-${globalThis.crypto?.randomUUID?.() || Date.now()}`;
  return saveAdminProduct({ ...product, id });
}

export function deleteAdminProduct(productId) {
  const id = String(productId);
  const catalog = readCatalog();
  const isCreatedHere = catalog.created.some((product) => String(product.id) === id);

  if (isCreatedHere) {
    catalog.created = catalog.created.filter((product) => String(product.id) !== id);
  } else if (!catalog.deleted.includes(id)) {
    catalog.deleted.push(id);
  }

  delete catalog.updated[id];
  if (!writeCatalog(catalog)) throw new Error("The browser could not save this demo change.");
}

export function applyAdminCatalogChanges(products, collectionSlug, { includeUnpublished = false } = {}) {
  const catalog = readCatalog();
  const deletedIds = new Set(catalog.deleted);
  const seenIds = new Set();

  const mergedProducts = products.flatMap((product) => {
    const id = String(product.id);
    if (deletedIds.has(id)) return [];

    const mergedProduct = {
      publicationStatus: "active",
      ...product,
      storeCollection: collectionSlug,
      ...catalog.updated[id],
    };
    if (mergedProduct.storeCollection !== collectionSlug) return [];

    seenIds.add(id);
    return [mergedProduct];
  });

  const movedProducts = Object.values(catalog.updated).filter((product) =>
    product.storeCollection === collectionSlug
    && !deletedIds.has(String(product.id))
    && !seenIds.has(String(product.id))
  );
  const newProducts = catalog.created.filter((product) =>
    product.storeCollection === collectionSlug && !deletedIds.has(String(product.id))
  );

  const catalogProducts = [...mergedProducts, ...movedProducts, ...newProducts];
  return includeUnpublished
    ? catalogProducts
    : catalogProducts.filter((product) => (product.publicationStatus || "active") === "active");
}
