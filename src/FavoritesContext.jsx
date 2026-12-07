import { createContext, useCallback, useContext, useEffect, useMemo, useState } from "react";
import { safeLocalStorageGetItem, safeLocalStorageSetItem, safeThumbnail } from "./storageSafety";

const FavoritesContext = createContext(null);
const FAVORITES_STORAGE_KEY = "kemra-demo-favorites";

function finiteNonNegativeNumber(value, fallback = 0) {
  const number = Number(value);
  return Number.isFinite(number) && number >= 0 ? number : fallback;
}

function sanitizeFavorite(item) {
  if (!item || typeof item !== "object") return null;
  const productId = item.productId ?? item.id ?? item.product?.id ?? item.Id ?? null;
  const safeImage = safeThumbnail(item.thumbnail ?? item.image ?? item.imageUrl ?? item.images?.[0]?.url ?? item.images?.[0]);
  return {
    productId,
    variantId: item.variantId ?? item.variant?.id ?? null,
    quantity: Math.max(1, Math.floor(Number(item.quantity) || 1)),
    price: finiteNonNegativeNumber(item.price?.min ?? item.price ?? item.priceSnapshot ?? 0),
    ...(safeImage ? { thumbnail: safeImage } : {}),
  };
}

function readStoredFavorites() {
  try {
    const storedFavorites = safeLocalStorageGetItem(FAVORITES_STORAGE_KEY);
    const parsedFavorites = storedFavorites ? JSON.parse(storedFavorites) : [];
    return Array.isArray(parsedFavorites)
      ? parsedFavorites.map(sanitizeFavorite).filter(Boolean)
      : [];
  } catch {
    // Corrupt legacy data is not allowed to break the store; valid items were read before stripping heavy fields.
    return [];
  }
}

export function FavoritesProvider({ children }) {
  const [favorites, setFavorites] = useState(readStoredFavorites);
  const [storageError, setStorageError] = useState(null);

  useEffect(() => {
    // Legacy full-product entries are rewritten as slim records; heavy fields are stripped, not item deletion.
    const result = safeLocalStorageSetItem(
      FAVORITES_STORAGE_KEY,
      JSON.stringify(favorites.map(sanitizeFavorite).filter(Boolean)),
    );
    const message = result.ok ? null : result.message;
    queueMicrotask(() => setStorageError(message));
  }, [favorites]);

  const toggleFavorite = (product) => {
    const slimProduct = sanitizeFavorite(product);
    if (!slimProduct) return;
    const productId = slimProduct.productId;
    setFavorites((currentFavorites) =>
      currentFavorites.some((item) => String(item.productId) === String(productId))
        ? currentFavorites.filter((item) => String(item.productId) !== String(productId))
        : [...currentFavorites, slimProduct]
    );
  };

  const removeFavorite = (productId) => {
    setFavorites((currentFavorites) =>
      currentFavorites.filter((item) => String(item.productId) !== String(productId))
    );
  };

  const isFavorite = useCallback(
    (productId) => favorites.some((item) => String(item.productId) === String(productId)),
    [favorites]
  );

  const value = useMemo(() => ({
    favorites,
    favoriteCount: favorites.length,
    toggleFavorite,
    removeFavorite,
    isFavorite,
    storageError,
  }), [favorites, isFavorite, storageError]);

  return <FavoritesContext.Provider value={value}>{children}</FavoritesContext.Provider>;
}

// This hook shares its context with a Fast Refresh component in this file.
// eslint-disable-next-line react-refresh/only-export-components
export function useFavorites() {
  const context = useContext(FavoritesContext);

  if (!context) {
    throw new Error("useFavorites must be used inside FavoritesProvider");
  }

  return context;
}
