import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import HeroSlider from "../../components/HeroSlider";
import CategoryHighlights from "../../components/CategoryHighlights";
import SlideProduct from "../../components/slideProducts/SlideProduct";
import AboutPage from "../AboutPage";
import ContactPage from "../ContactPage";
import { getProducts, getProductsByCategory, getProductCategories } from "../../services/products";
import "./Home.css";

function Home() {
  const [collections, setCollections] = useState([]);
  const [products, setProducts] = useState({});
  const [allProducts, setAllProducts] = useState([]);
  const [errors, setErrors] = useState({});
  const [isAllProductsLoading, setIsAllProductsLoading] = useState(true);
  const [loadingCategories, setLoadingCategories] = useState({});
  const requestControllers = useRef({});

  // Dynamic departments from the public API; ordered; home-enabled; visible; with images.
  // No hardcoded departments, no localStorage, no mock data.
  useEffect(() => {
    const controller = new AbortController();
    getProductCategories({ signal: controller.signal })
      .then((items) => {
        if (controller.signal.aborted) return;
        const home = items
          .filter((c) => c.parentId == null && !c.isComingSoon && c.showOnHome)
          .sort((a, b) => (a.position ?? 0) - (b.position ?? 0) || a.slug.localeCompare(b.slug));
        setCollections(home);
      })
      .catch(() => { if (!controller.signal.aborted) setCollections([]); });
    return () => controller.abort();
  }, []);

  const categories = useMemo(() => collections.map((collection) => collection.slug), [collections]);
  const collectionTitles = useMemo(() => Object.fromEntries(collections.map(({ slug, name }) => [slug, name])), [collections]);
  const collectionDescriptions = useMemo(() => Object.fromEntries(collections.map(({ slug, description }) => [slug, description || ""])), [collections]);
  const collectionImages = useMemo(() => Object.fromEntries(collections.map(({ slug, imageUrl }) => [slug, imageUrl || null])), [collections]);

  const loadCategory = useCallback(async (category, controller) => {
    try {
      const categoryProducts = await getProductsByCategory(category, { signal: controller.signal });
      if (!controller.signal.aborted) setProducts((current) => ({ ...current, [category]: categoryProducts }));
    } catch (error) {
      if (error.name !== "AbortError" && !controller.signal.aborted) {
        setErrors((current) => ({ ...current, [category]: "We couldn't load these products. Please try again." }));
        setProducts((current) => ({ ...current, [category]: [] }));
      }
    } finally {
      if (!controller.signal.aborted) setLoadingCategories((current) => ({ ...current, [category]: false }));
    }
  }, []);

  const loadAllProducts = useCallback(async (controller) => {
    try {
      const productsList = await getProducts({ signal: controller.signal });
      if (!controller.signal.aborted) setAllProducts(productsList);
    } catch (error) {
      if (error.name !== "AbortError" && !controller.signal.aborted) {
        setErrors((current) => ({ ...current, "all-products": "We couldn't load all products. Please try again." }));
        setAllProducts([]);
      }
    } finally {
      if (!controller.signal.aborted) setIsAllProductsLoading(false);
    }
  }, []);

  useEffect(() => {
    const controllers = Object.fromEntries([...categories, "all-products"].map((key) => [key, new AbortController()]));
    requestControllers.current = controllers;
    queueMicrotask(() => setLoadingCategories(Object.fromEntries(categories.map((category) => [category, true]))));

    queueMicrotask(() => {
      if (Object.values(controllers).some((controller) => controller.signal.aborted)) return;
      categories.forEach((category) => loadCategory(category, controllers[category]));
      loadAllProducts(controllers["all-products"]);
    });

    return () => { Object.values(controllers).forEach((controller) => controller.abort()); };
  }, [categories, loadAllProducts, loadCategory]);

  const retryCategory = (category) => {
    const controller = new AbortController();
    requestControllers.current[category]?.abort();
    requestControllers.current[category] = controller;
    setLoadingCategories((current) => ({ ...current, [category]: true }));
    setErrors((current) => ({ ...current, [category]: "" }));
    loadCategory(category, controller);
  };

  const retryAllProducts = () => {
    const controller = new AbortController();
    requestControllers.current["all-products"]?.abort();
    requestControllers.current["all-products"] = controller;
    setIsAllProductsLoading(true);
    setErrors((current) => ({ ...current, "all-products": "" }));
    loadAllProducts(controller);
  };

  return (
    <div>
      <HeroSlider />
      <CategoryHighlights />

      {categories.map((category) => (
        <SlideProduct
          key={category}
          id={category}
          data={products[category] || []}
          title={collectionTitles[category] || category}
          description={collectionDescriptions[category] || ""}
          imageUrl={collectionImages[category]}
          loading={loadingCategories[category]}
          error={errors[category]}
          onRetry={() => retryCategory(category)}
        />
      ))}

      <SlideProduct id="all-products" data={allProducts} title="All Products" loading={isAllProductsLoading} error={errors["all-products"]} onRetry={retryAllProducts} />

      <AboutPage />
      <ContactPage />
    </div>
  );
}

export default Home;
