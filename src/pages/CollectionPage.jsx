import { useEffect, useState } from "react";
import { Link, useParams } from "react-router-dom";
import Product, { ProductSkeleton } from "../components/slideProducts/Product";
import { getProductCollections, getProductsByCollection } from "../services/products";

import "../components/slideProducts/SlideProduct.css";
import "./CategoryPage.css";

// Public marketing-collection landing page (/collection/:slug), mirroring the
// category page structure and data flow: the collection itself resolves from the
// public catalog list, products load through the collectionSlug query. Unknown
// slugs get a calm not-found state instead of a broken page.
function CollectionPage() {
  const { slug } = useParams();
  const [collection, setCollection] = useState(null);
  const [products, setProducts] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [retryToken, setRetryToken] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError("");
    (async () => {
      try {
        const collections = await getProductCollections({ signal: controller.signal });
        if (controller.signal.aborted) return;
        const match = collections.find((c) => c.slug === slug);
        setCollection(match || null);
        if (!match) {
          setProducts([]);
          return;
        }
        const items = await getProductsByCollection(slug, { signal: controller.signal });
        if (!controller.signal.aborted) setProducts(items);
      } catch (requestError) {
        if (requestError.name !== "AbortError") {
          setError("We couldn’t load this collection. Please try again.");
          setCollection(null);
          setProducts([]);
        }
      } finally {
        if (!controller.signal.aborted) setLoading(false);
      }
    })();
    return () => controller.abort();
  }, [slug, retryToken]);

  const retryLoading = () => {
    setCollection(null);
    setProducts([]);
    setError("");
    setLoading(true);
    setRetryToken((current) => current + 1);
  };

  if (loading) {
    return (
      <section className="category-page container" aria-label="Loading collection">
        <div className="category-page-grid">
          {Array.from({ length: 6 }, (_, index) => <ProductSkeleton key={index} />)}
        </div>
      </section>
    );
  }

  if (error) {
    return (
      <section className="category-page container">
        <p className="category-page-message is-error" role="alert">{error}</p>
        <button className="category-page-retry" type="button" onClick={retryLoading}>Try again</button>
      </section>
    );
  }

  if (!collection) {
    return (
      <section className="category-page container" aria-labelledby="collection-page-title">
        <header className="category-page-heading">
          <p className="category-page-eyebrow">Collection</p>
          <h2 id="collection-page-title">Collection not found</h2>
          <p>This collection is not available. It may have been removed or the link is incorrect.</p>
        </header>
        <Link className="category-page-retry" to="/">Back to home</Link>
      </section>
    );
  }

  return (
    <section className="category-page container" aria-labelledby="collection-page-title">
      <header className="category-page-heading">
        <p className="category-page-eyebrow">Collection</p>
        <h2 id="collection-page-title">{collection.name}</h2>
        {collection.description ? <p>{collection.description}</p> : null}
        {collection.imageUrl ? <img className="category-page-hero-image" src={collection.imageUrl} alt={collection.name} loading="lazy" /> : null}
        <p>Showing {products.length} of {products.length} products</p>
      </header>
      {products.length === 0 ? (
        <p className="category-page-message">No products are available in this collection yet.</p>
      ) : (
        <div className="category-page-grid">
          {products.map((product) => <Product key={product.id} item={product} />)}
        </div>
      )}
    </section>
  );
}

export default CollectionPage;
