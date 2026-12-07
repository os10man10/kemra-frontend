import { useEffect, useMemo, useState } from "react";
import { Link } from "react-router-dom";
import Product from "../components/slide Products/Product";
import { useFavorites } from "../FavoritesContext";
import { getProduct } from "../services/products";
import "./favorites.css";

function FavoritesPage() {
  const { favorites, storageError } = useFavorites();
  const [catalogProducts, setCatalogProducts] = useState([]);
  const [catalogError, setCatalogError] = useState("");
  const [catalogLoading, setCatalogLoading] = useState(false);

  const favoriteProductIdsKey = useMemo(() => {
    const ids = [...new Set(
      favorites
        .map((item) => item.productId ?? item.id)
        .filter((id) => id != null)
        .map(String)
    )].sort();
    return JSON.stringify(ids);
  }, [favorites]);

  useEffect(() => {
    const controller = new AbortController();
    const ids = JSON.parse(favoriteProductIdsKey);
    if (ids.length === 0) return () => controller.abort();

    queueMicrotask(() => { if (!controller.signal.aborted) setCatalogLoading(true); });
    queueMicrotask(() => { if (!controller.signal.aborted) setCatalogError(""); });
    Promise.allSettled(ids.map((id) => getProduct(id, { signal: controller.signal })))
      .then((results) => {
        if (controller.signal.aborted) return;
        const loaded = results.flatMap((result) => result.status === "fulfilled" && result.value ? [result.value] : []);
        setCatalogProducts(loaded);
        if (loaded.length < ids.length) {
          setCatalogError("Some saved products could not be loaded from the catalog. Your saved selections were not removed.");
        }
      })
      .finally(() => { if (!controller.signal.aborted) setCatalogLoading(false); });

    return () => controller.abort();
  }, [favoriteProductIdsKey]);

  const productsById = useMemo(
    () => new Map(catalogProducts.map((product) => [String(product.id), product])),
    [catalogProducts],
  );
  const renderedProducts = favorites.flatMap((item) => {
    const product = productsById.get(String(item.productId ?? item.id));
    return product ? [product] : [];
  });

  return (
    <section className="favorites-page container">
      <div className="favorites-page-heading">
        <p className="favorites-eyebrow">Your selection</p>
        <h1>Favorites</h1>
        <p>{favorites.length} saved {favorites.length === 1 ? "product" : "products"}</p>
      </div>

      {storageError && <p className="favorites-storage-error" role="alert">{storageError}</p>}
      {catalogError && <p className="favorites-storage-error" role="alert">{catalogError}</p>}

      {favorites.length === 0 ? (
        <div className="favorites-empty-state">
          <h2>No favorites yet</h2>
          <p>Tap the heart on a product to save it here.</p>
          <Link to="/">Explore products</Link>
        </div>
      ) : renderedProducts.length === 0 ? (
        <div className="favorites-empty-state" role="status">
          <h2>{catalogLoading ? "Loading saved products" : "Saved products are temporarily unavailable"}</h2>
          <p>Your saved selections remain stored; catalog details and images are loaded when available.</p>
        </div>
      ) : (
        <div className="favorites-grid">
          {renderedProducts.map((item) => <Product item={item} key={String(item.id)} />)}
        </div>
      )}
    </section>
  );
}

export default FavoritesPage;
