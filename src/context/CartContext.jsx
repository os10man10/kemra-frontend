import { createContext, useContext, useEffect, useMemo, useRef, useState } from "react";
import { getProducts } from "../services/products";

import { getProductVariant, getProductVariantInventory } from "../productVariants";
import { normalizeDiscountCode, validateDiscountCode } from "../pages/Admin/adminDiscounts";
import { safeLocalStorageGetItem, safeLocalStorageSetItem, safeThumbnail } from "../storageSafety";

const CartContext = createContext(null);
const CART_STORAGE_KEY = "kemra-demo-cart";
const CART_DISCOUNT_KEY = "kemra-demo-cart-discount";
const EMPTY_CART_ITEMS = [];

function sanitizeCartItem(item) {
  if (!item || typeof item !== "object") return null;
  const safeImage = safeThumbnail(item.thumbnail ?? item.image ?? item.imageUrl ?? item.images?.[0]?.url ?? item.images?.[0]);
  return {
    productId: item.productId ?? item.id ?? item.product?.id ?? null,
    variantId: item.variantId ?? null,
    quantity: Math.max(0, Math.floor(Number(item.quantity) || 0)),
    price: Number.isFinite(Number(item.price ?? item.priceSnapshot ?? item.unitPrice)) && Number(item.price ?? item.priceSnapshot ?? item.unitPrice) >= 0
      ? Number(item.price ?? item.priceSnapshot ?? item.unitPrice)
      : 0,
    ...(safeImage ? { thumbnail: safeImage } : {}),
  };
}

function readStoredCart() {
  try {
    const storedCart = safeLocalStorageGetItem(CART_STORAGE_KEY);
    const parsedCart = storedCart ? JSON.parse(storedCart) : [];
    if (!Array.isArray(parsedCart)) return [];
    // Strip legacy full products/base64/render caches while retaining every sellable item.
    return parsedCart.map((item) => {
      const slimItem = sanitizeCartItem(item);
      if (!slimItem) return null;
      if (item.variants && typeof item.variants === "object" && !Array.isArray(item.variants)) {
        // In-memory legacy selection can rehydrate by matching; it is never re-persisted.
        slimItem.variants = { ...item.variants };
      }
      return slimItem;
    }).filter(Boolean);
  } catch {
    return [];
  }
}

function serializeCartItems(items) {
  return items.map(sanitizeCartItem).filter(Boolean);
}

function selectedOptionsForItem(product, item) {
  const savedOptions = item.variants;
  if (savedOptions && typeof savedOptions === "object" && !Array.isArray(savedOptions) && Object.keys(savedOptions).length > 0) {
    return savedOptions;
  }
  if (item.variantId != null && Array.isArray(product.variants)) {
    const matchingVariant = product.variants.find((variant) => String(variant.id) === String(item.variantId));
    if (matchingVariant?.options) return matchingVariant.options;
  }
  return {};
}

function variantKey(variants = {}) {
  return Object.keys(variants)
    .sort()
    .map((key) => `${key}:${variants[key]}`)
    .join("|");
}

function readStoredDiscountCode() {
  try {
    return normalizeDiscountCode(safeLocalStorageGetItem(CART_DISCOUNT_KEY));
  } catch {
    return "";
  }
}

export function CartProvider({ children }) {
  const [items, setItems] = useState(readStoredCart);
  const [discountCode, setDiscountCode] = useState(readStoredDiscountCode);
  const [isCatalogValidated, setIsCatalogValidated] = useState(false);
  const [discountResult, setDiscountResult] = useState(null);
  const [isDiscountValidating, setIsDiscountValidating] = useState(false);
  const [notification, setNotification] = useState(null);
  const [storageError, setStorageError] = useState(null);
  const notificationId = useRef(0);
  const itemsRef = useRef(items);

  useEffect(() => {
    itemsRef.current = items;
  }, [items]);

  useEffect(() => {
    try {
      if (discountCode) {
        const result = safeLocalStorageSetItem(CART_DISCOUNT_KEY, discountCode);
        const message = result.ok ? null : result.message;
        queueMicrotask(() => setStorageError(message));
      } else {
        window.localStorage.removeItem(CART_DISCOUNT_KEY);
      }
    } catch {
      queueMicrotask(() => setStorageError("Browser storage could not save this change. It remains available for this session."));
    }
  }, [discountCode]);



  useEffect(() => {
    const controller = new AbortController();

    getProducts({ signal: controller.signal, includeUnpublished: true })
      .then((products) => {
        const purchasableProducts = products.filter((product) => !["draft", "archived"].includes(product.publicationStatus));
        const productsById = new Map(purchasableProducts.map((product) => [String(product.id), product]));
        setItems((currentItems) => {
          const quantitiesByProduct = new Map();
          return currentItems.flatMap((item) => {
            const product = productsById.get(String(item.productId));
            // Never erase a saved slim item merely because catalog hydration is unavailable
            // or a legacy selection is no longer valid; checkout can reject it explicitly.
            if (!product) return [{ ...item }];

            const selectedVariants = selectedOptionsForItem(product, item);
            const managedVariants = Array.isArray(product.variants) && product.variants.length > 0;
            const variant = managedVariants ? getProductVariant(product, selectedVariants) : null;
            if (managedVariants && !variant) return [{ ...item, variants: selectedVariants }];
            const inventory = managedVariants
              ? getProductVariantInventory(product, selectedVariants)
              : { stock: (product.stock != null && Number.isFinite(Number(product.stock))) ? Math.max(0, Number(product.stock)) : null, price: Number(product.price) };
            const keyForVariant = managedVariants ? variantKey(selectedVariants) : "";
            const inventoryKey = managedVariants ? `${product.id}:${keyForVariant}` : String(item.productId);
            const cartKey = `${product.id}:${keyForVariant}`;
            const stock = inventory.stock;
            const alreadyKept = quantitiesByProduct.get(inventoryKey) || 0;
            const savedQuantity = Math.max(0, Math.floor(Number(item.quantity) || 0));
            const quantity = stock === null ? savedQuantity : Math.min(savedQuantity, Math.max(0, stock - alreadyKept));
            quantitiesByProduct.set(inventoryKey, alreadyKept + quantity);
            return [{
              ...item,
              productId: product.id,
              title: product.title,
              category: product.category,
              thumbnail: safeThumbnail(item.thumbnail ?? product.thumbnail) ?? undefined,
              cartKey,
              variants: selectedVariants,
              // The public list DTO omits variants. Keep the real selected variant ID and
              // its price snapshot until checkout revalidates both on the server.
              variantId: managedVariants ? inventory.variantId ?? null : item.variantId ?? null,
              price: managedVariants ? inventory.price : item.variantId != null ? item.price : inventory.price,
              stock,
              inventoryKey,
              quantity,
            }];
          });
        });
      })
      .catch((error) => {
        if (error.name !== "AbortError") {
          // Catalog refresh failure must not delete or strip already saved sellable items.
          setStorageError("Catalog details could not be refreshed. Saved items were kept; checkout will revalidate them.");
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) setIsCatalogValidated(true);
      });

    return () => controller.abort();
  }, []);

  useEffect(() => {
    // Only slim recovery fields are persisted; full products, base64 images and render caches stay out.
    const result = safeLocalStorageSetItem(CART_STORAGE_KEY, JSON.stringify(serializeCartItems(items)));
    const message = result.ok ? null : result.message;
    queueMicrotask(() => setStorageError(message));
  }, [items]);

  const addToCart = (product, variants, quantity) => {
    const requestedQuantity = Math.max(0, Math.floor(Number(quantity) || 0));
    const managedVariants = Array.isArray(product.variants) && product.variants.length > 0;
    const matchingVariant = managedVariants ? getProductVariant(product, variants) : null;
    const inventory = managedVariants
      ? getProductVariantInventory(product, variants)
      : { stock: (product.stock != null && Number.isFinite(Number(product.stock))) ? Math.max(0, Number(product.stock)) : null, price: Number(product.price) };
    const stock = managedVariants && !matchingVariant ? 0 : inventory.stock;
    const price = inventory.price;
    const variantKey = Object.keys(variants)
      .sort()
      .map((key) => `${key}:${variants[key]}`)
      .join("|");
    const cartKey = `${product.id}:${variantKey}`;
    const inventoryKey = managedVariants ? cartKey : String(product.id);
    const currentQuantity = itemsRef.current
      .filter((item) => (item.inventoryKey ?? String(item.productId)) === inventoryKey)
      .reduce((total, item) => total + item.quantity, 0);
    const allowedQuantity = stock === null ? requestedQuantity : Math.min(requestedQuantity, Math.max(0, stock - currentQuantity));

    notificationId.current += 1;
    setNotification({
      id: notificationId.current,
      productTitle: product.title,
      type: allowedQuantity > 0 ? "added" : "limit",
    });

    if (allowedQuantity <= 0) return 0;

    setItems((currentItems) => {
      const existingItem = currentItems.find((item) => item.cartKey === cartKey);

      if (existingItem) {
        return currentItems.map((item) =>
          item.cartKey === cartKey
            ? { ...item, stock, price, inventoryKey, quantity: Math.min(item.quantity + allowedQuantity, stock ?? Infinity) }
            : item
        );
      }

      return [
        ...currentItems,
        {
          cartKey,
          productId: product.id,
          title: product.title,
          category: product.category,
          thumbnail: product.thumbnail,
          price,
          stock,
          inventoryKey,
          variantId: inventory.variantId ?? null,
          variants,
          quantity: allowedQuantity,
        },
      ];
    });

    return allowedQuantity;
  };

  const updateQuantity = (cartKey, quantity) => {
    const requestedQuantity = Math.max(1, Math.floor(Number(quantity) || 1));
    setItems((currentItems) => {
      const targetItem = currentItems.find((item) => item.cartKey === cartKey);
      if (!targetItem) return currentItems;

      const quantityOfOtherOptions = currentItems
        .filter((item) => item.cartKey !== cartKey
          && (item.inventoryKey ?? String(item.productId)) === (targetItem.inventoryKey ?? String(targetItem.productId)))
        .reduce((total, item) => total + item.quantity, 0);
      const maxQuantity = targetItem.stock == null
        ? Infinity
        : Math.max(0, targetItem.stock - quantityOfOtherOptions);
      const nextQuantity = Math.min(requestedQuantity, maxQuantity);

      return currentItems.map((item) =>
        item.cartKey === cartKey ? { ...item, quantity: nextQuantity } : item
      );
    });
  };

  const removeFromCart = (cartKey) => {
    setItems((currentItems) => currentItems.filter((item) => item.cartKey !== cartKey));
  };

  const applyDiscountCode = async (code) => {
    const currentSubtotal = itemsRef.current.reduce(
      (total, item) => total + (item.stock === 0 || item.quantity <= 0 ? 0 : item.price * item.quantity),
      0
    );
    setIsDiscountValidating(true);
    try {
      const result = await validateDiscountCode(code, currentSubtotal);
      setDiscountResult(result);
      if (result.valid) setDiscountCode(normalizeDiscountCode(code));
      return result;
    } finally {
      setIsDiscountValidating(false);
    }
  };

  const removeDiscountCode = () => { setDiscountCode(""); setDiscountResult(null); };
  const clearCart = () => {
    setItems([]);
    setDiscountCode("");
  };

  const visibleItems = isCatalogValidated ? items : EMPTY_CART_ITEMS;
  const itemCount = visibleItems.reduce((total, item) => total + (item.stock === 0 ? 0 : item.quantity), 0);
  const subtotal = visibleItems.reduce(
    (total, item) => total + (item.stock === 0 || item.quantity <= 0 ? 0 : item.price * item.quantity),
    0
  );
  useEffect(() => {
    if (!discountCode) return undefined;
    const controller = new AbortController();
    Promise.resolve()
      .then(() => validateDiscountCode(discountCode, subtotal))
      .then((result) => { if (!controller.signal.aborted) setDiscountResult(result); })
      .catch((error) => {
        if (!controller.signal.aborted && error.name !== "AbortError") setDiscountResult({ valid: false, message: "The discount service is unavailable. Try again later.", discountAmount: 0 });
      })
      .finally(() => { if (!controller.signal.aborted) setIsDiscountValidating(false); });
    return () => controller.abort();
  }, [discountCode, subtotal]);
  const discountAmount = discountResult?.valid ? discountResult.discountAmount : 0;
  const value = useMemo(() => ({
    items: visibleItems,
    itemCount,
    subtotal,
    discountCode,
    discountAmount,
    discountMessage: discountResult?.valid ? discountResult.message : discountResult?.message || "",
    isDiscountValidating,
    applyDiscountCode,
    removeDiscountCode,
    clearCart,
    addToCart,
    updateQuantity,
    removeFromCart,
    notification,
    storageError,
  }), [visibleItems, itemCount, subtotal, discountCode, discountAmount, discountResult?.valid, discountResult?.message, isDiscountValidating, notification, storageError]);

  return <CartContext.Provider value={value}>{children}</CartContext.Provider>;
}

// The provider and its consumer hook intentionally live together with the context.
// eslint-disable-next-line react-refresh/only-export-components
export function useCart() {
  const context = useContext(CartContext);

  if (!context) {
    throw new Error("useCart must be used inside CartProvider");
  }

  return context;
}
