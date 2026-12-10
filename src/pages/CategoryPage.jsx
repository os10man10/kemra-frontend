import { useEffect, useMemo, useState } from "react";
import { useParams, useSearchParams } from "react-router-dom";
import Product, { ProductSkeleton } from "../components/slideProducts/Product";
import { getProductsByCategory, getProductCategories } from "../services/products";

import "../components/slideProducts/SlideProduct.css";
import "./CategoryPage.css";

function CategoryPage() {
  const { category } = useParams();
  const [searchParams] = useSearchParams();
  const selectedAudience = searchParams.get("audience")?.toLowerCase() || "";
  const [categories, setCategories] = useState(null);
  useEffect(() => {
    const controller = new AbortController();
    getProductCategories({ signal: controller.signal })
      .then((items) => { if (!controller.signal.aborted) setCategories(items); })
      .catch(() => { if (!controller.signal.aborted) setCategories([]); });
    return () => controller.abort();
  }, []);
  if (categories === null) return <p role="status">Loading category…</p>;
  const match = categories.find((c) => c.slug === category);
  const title = match?.name || category.replaceAll("-", " ");
  return <CategoryPageContent key={`${category}:${selectedAudience}`} category={category} categoryTitle={title} categoryDescription={match?.description || ""} selectedAudience={selectedAudience} />;
}

function CategoryPageContent({ category, categoryTitle, categoryDescription, selectedAudience }) {
  const [products, setProducts] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [retryToken, setRetryToken] = useState(0);
  const [sortBy, setSortBy] = useState("featured");
  const [minimumPrice, setMinimumPrice] = useState("");
  const [maximumPrice, setMaximumPrice] = useState("");
  const title = categoryTitle || category.replaceAll("-", " ");
  // Audience filtering happens on the server via the `audience` request
  // parameter below; there is no client-side audience filtering.
  const visibleProducts = useMemo(() => {
    const filtered = products.filter((product) => {
      const matchesMinimum = minimumPrice === "" || product.price >= Number(minimumPrice);
      const matchesMaximum = maximumPrice === "" || product.price <= Number(maximumPrice);
      return matchesMinimum && matchesMaximum;
    });

    if (sortBy === "price-low") filtered.sort((a, b) => a.price - b.price);
    if (sortBy === "price-high") filtered.sort((a, b) => b.price - a.price);
    return filtered;
  }, [products, minimumPrice, maximumPrice, sortBy]);

  const hasActiveFilters = minimumPrice !== "" || maximumPrice !== "";

  const clearFilters = () => {
    setMinimumPrice("");
    setMaximumPrice("");
    setSortBy("featured");
  };

  const retryLoading = () => {
    setProducts([]);
    setError("");
    setLoading(true);
    setRetryToken((current) => current + 1);
  };

  useEffect(() => {
    const controller = new AbortController();

    getProductsByCategory(category, {
      limit: 0,
      audience: selectedAudience,
      signal: controller.signal,
    })
      .then((categoryProducts) => {
        if (!controller.signal.aborted) setProducts(categoryProducts);
      })
      .catch((requestError) => {
        if (requestError.name !== "AbortError") {
          setError("We couldn’t load these products. Please try again.");
          setProducts([]);
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });

    return () => controller.abort();
  }, [category, selectedAudience, retryToken]);

  return (
    <section className="category-page container" aria-labelledby="category-page-title">
      <header className="category-page-heading">
        <p className="category-page-eyebrow">Explore collection</p>
        <h2 id="category-page-title">
          {title}
        </h2>
        {categoryDescription ? <p>{categoryDescription}</p> : null}
        {!loading && !error && (
          <p>
            Showing {visibleProducts.length} of {products.length} products
          </p>
        )}
      </header>

      {error && (
        <div className="category-page-error" role="alert">
          <p className="category-page-message is-error">{error}</p>
          <button className="category-page-retry" type="button" onClick={retryLoading}>
            Try again
          </button>
        </div>
      )}
      {!loading && !error && products.length > 0 && (
        <div className="category-page-toolbar" aria-label="Product filters and sorting">
          <label className="category-page-sort">
            <span>Sort by</span>
            <select value={sortBy} onChange={(event) => setSortBy(event.target.value)}>
              <option value="featured">Recommended</option>
              <option value="price-low">Price: low to high</option>
              <option value="price-high">Price: high to low</option>
            </select>
          </label>

          <div className="category-page-price-filter">
            <span>Price</span>
            <label>
              <span className="visually-hidden">Minimum price</span>
              <input
                type="number"
                min="0"
                placeholder="Min"
                value={minimumPrice}
                onChange={(event) => setMinimumPrice(event.target.value)}
              />
            </label>
            <span aria-hidden="true">–</span>
            <label>
              <span className="visually-hidden">Maximum price</span>
              <input
                type="number"
                min="0"
                placeholder="Max"
                value={maximumPrice}
                onChange={(event) => setMaximumPrice(event.target.value)}
              />
            </label>
          </div>

          {(hasActiveFilters || sortBy !== "featured") && (
            <button className="category-page-clear" type="button" onClick={clearFilters}>
              Clear filters
            </button>
          )}
        </div>
      )}
      {loading && (
        <div className="category-page-grid" aria-label={`Loading ${title}`}>
          {Array.from({ length: 6 }, (_, index) => <ProductSkeleton key={index} />)}
        </div>
      )}
      {!loading && !error && products.length === 0 && (
          <p className="category-page-message">
            No products are available in this collection yet.
          </p>
      )}
      {!loading && !error && products.length > 0 && visibleProducts.length === 0 && (
        <p className="category-page-message">No products match these filters.</p>
      )}
      {!loading && !error && visibleProducts.length > 0 && (
        <div className="category-page-grid">
          {visibleProducts.map((product) => <Product key={product.id} item={product} />)}
        </div>
      )}
    </section>
  );
}

export default CategoryPage;
