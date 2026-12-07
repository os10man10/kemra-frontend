import { useEffect, useState } from "react";
import { getProductCategories } from "../services/products";
import "./CategoryHighlights.css";

function CategoryHighlights() {
  const [categories, setCategories] = useState([]);

  useEffect(() => {
    const controller = new AbortController();
    getProductCategories({ signal: controller.signal })
      .then((items) => {
        if (!controller.signal.aborted) {
          setCategories(items
            .filter((c) => c.isComingSoon)
            .sort((a, b) => (a.position ?? 0) - (b.position ?? 0)));
        }
      })
      .catch(() => { /* dynamic; render nothing on failure */ });
    return () => controller.abort();
  }, []);

  if (categories.length === 0) return null;

  return (
    <section className="category-highlights container" aria-labelledby="category-highlights-title">
      <header className="category-highlights__heading">
        <p>On the horizon</p>
        <h2 id="category-highlights-title">Coming soon</h2>
      </header>
      <div className="category-highlights__grid">
        {categories.map((category) => (
          <article className="category-highlight" key={category.slug}>
            {(category.imageUrl) ? <img src={category.imageUrl} alt="" loading="lazy" /> : null}
            <span className="category-highlight__ornament" aria-hidden="true">K</span>
            <span className="category-highlight__label">{category.name}</span>
            <span className="category-highlight__action">Coming soon</span>
          </article>
        ))}
      </div>
    </section>
  );
}

export default CategoryHighlights;
