import { createContext, useContext, useEffect, useMemo, useState } from "react";
import { safeLocalStorageGetItem, safeLocalStorageSetItem } from "./storageSafety";

const RatingContext = createContext(null);
const RATINGS_STORAGE_KEY = "kemra-demo-ratings";

function readStoredRatings() {
  try {
    const storedRatings = safeLocalStorageGetItem(RATINGS_STORAGE_KEY);
    const parsedRatings = storedRatings ? JSON.parse(storedRatings) : {};
    return parsedRatings && typeof parsedRatings === "object" && !Array.isArray(parsedRatings)
      ? parsedRatings
      : {};
  } catch {
    return {};
  }
}

export function RatingProvider({ children }) {
  const [ratings, setRatings] = useState(readStoredRatings);
  const [storageError, setStorageError] = useState(null);

  useEffect(() => {
    const result = safeLocalStorageSetItem(RATINGS_STORAGE_KEY, JSON.stringify(ratings));
    const message = result.ok ? null : result.message;
    queueMicrotask(() => setStorageError(message));
  }, [ratings]);

  const setProductRating = (productId, value) => {
    if (!Number.isInteger(value) || value < 1 || value > 5) return;
    setRatings((currentRatings) => ({ ...currentRatings, [productId]: value }));
  };

  const value = useMemo(() => ({ ratings, setProductRating, storageError }), [ratings, storageError]);

  return <RatingContext.Provider value={value}>{children}</RatingContext.Provider>;
}

// This hook shares its context with a Fast Refresh component in this file.
// eslint-disable-next-line react-refresh/only-export-components
export function useRatings() {
  const context = useContext(RatingContext);

  if (!context) {
    throw new Error("useRatings must be used inside RatingProvider");
  }

  return context;
}
