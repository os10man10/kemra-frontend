import { useCallback, useEffect, useMemo, useState } from "react";
import { Link, useSearchParams } from "react-router-dom";
import { FiArchive, FiArrowLeft, FiArrowRight, FiEdit2, FiPackage, FiPlus, FiSearch, FiStar, FiTrash2 } from "react-icons/fi";
import {
  getLowStockThreshold,
  isProductLowStock,
  isProductOutOfStock,
} from "./adminCatalog";
import {
  archiveAdminProduct,
  createAdminProduct,
  getAdminProduct,
  listAdminCategories,
  listAdminProducts,
  updateAdminProduct,
} from "../../services/adminProducts";
import ProductDescriptionEditor from "./ProductDescriptionEditor";
import { descriptionText, sanitizeDescriptionHtml } from "./descriptionSanitizer";
import "./AdminProductsPage.css";

const PRODUCTS_PER_PAGE = 50;

const AUDIENCES = [
  { id: 1, code: "Men", label: "Men" },
  { id: 2, code: "Women", label: "Women" },
  { id: 3, code: "Children", label: "Children" },
  { id: 4, code: "Unisex", label: "Unisex" },
  { id: 5, code: "NotSpecified", label: "Not specified" },
];

const STATUS_LABELS = {
  draft: "Draft",
  published: "Published",
  archived: "Archived",
};

function generatedProductHandle(title) {
  return String(title || "")
    .normalize("NFD")
    .replace(/[\u0300-\u036f]/g, "")
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, "-")
    .replace(/^-|-$/g, "");
}

function splitTags(value) {
  if (Array.isArray(value)) {
    return value.map((tag) => String(tag || "").trim()).filter(Boolean);
  }
  return String(value || "")
    .split(",")
    .map((tag) => tag.trim())
    .filter(Boolean);
}

function profitMetrics(priceValue, costValue) {
  if (costValue === "" || costValue == null) return null;
  const price = Number(priceValue);
  const cost = Number(costValue);
  if (!Number.isFinite(price) || !Number.isFinite(cost)) return null;
  return { profit: price - cost, margin: price > 0 ? ((price - cost) / price) * 100 : null };
}

function inventoryTotalForSort(product) {
  const stock = Number(product.inventoryQuantity);
  return Number.isFinite(stock) ? stock : -1;
}

function isHttpImageUrl(value) {
  try {
    const url = new URL(value);
    return ["http:", "https:"].includes(url.protocol) && !url.username && !url.password;
  } catch {
    return false;
  }
}

function mapListItem(item) {
  return {
    id: item.id,
    title: item.title || "",
    brand: item.brand || "",
    categoryId: item.categoryId,
    categorySlug: item.categorySlug || "",
    categoryName: item.categoryName || item.categorySlug || "Uncategorized",
    audienceId: item.audienceId,
    audienceCode: item.audienceCode || "NotSpecified",
    price: item.price,
    compareAtPrice: item.compareAtPrice,
    costPerItem: item.costPerItem,
    publicationStatus: item.publicationStatus || "draft",
    seoHandle: item.seoHandle || "",
    primaryImageUrl: item.primaryImageUrl || "",
    inventoryQuantity: item.inventoryQuantity,
    reservedQuantity: item.reservedQuantity,
    hasVariants: Boolean(item.hasVariants),
    tags: splitTags(item.tags),
    stock: item.inventoryQuantity,
    thumbnail: item.primaryImageUrl || "",
  };
}

const initialForm = {
  title: "",
  description: "",
  seoTitle: "",
  seoDescription: "",
  seoHandle: "",
  categoryId: "",
  categorySlug: "",
  audienceId: 4,
  audienceCode: "Unisex",
  publicationStatus: "draft",
  price: "",
  compareAtPrice: "",
  costPerItem: "",
  stock: "",
  images: [],
  tags: [],
  brand: "",
};

function formFromDetail(detail) {
  return {
    ...initialForm,
    title: detail.title || "",
    description: detail.description || "",
    seoTitle: detail.seoTitle || "",
    seoDescription: detail.seoDescription || "",
    seoHandle: detail.seoHandle || "",
    categoryId: detail.categoryId ?? "",
    categorySlug: detail.categorySlug || "",
    audienceId: detail.audienceId ?? 5,
    audienceCode: detail.audienceCode || "NotSpecified",
    publicationStatus: detail.publicationStatus || "draft",
    price: String(detail.price ?? ""),
    compareAtPrice: String(detail.compareAtPrice ?? ""),
    costPerItem: String(detail.costPerItem ?? ""),
    stock: String(detail.inventoryQuantity ?? ""),
    images: Array.isArray(detail.images) ? detail.images.filter(Boolean) : [],
    tags: splitTags(detail.tags),
    brand: detail.brand || "",
  };
}

function AdminProductsPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const requestedInventoryFilter = searchParams.get("inventory");
  const inventoryFilter = requestedInventoryFilter === "low" || requestedInventoryFilter === "out"
    ? requestedInventoryFilter
    : "all";
  const requestedStatusFilter = searchParams.get("status");
  const initialStatusFilter = requestedStatusFilter === "active"
    ? "published"
    : ["draft", "published", "archived"].includes(requestedStatusFilter)
      ? requestedStatusFilter
      : "all";

  const [products, setProducts] = useState([]);
  const [categories, setCategories] = useState([]);
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState("");
  const [notice, setNotice] = useState("");
  const [search, setSearch] = useState("");
  const [currentPage, setCurrentPage] = useState(1);
  const [collectionFilter, setCollectionFilter] = useState("all");
  const [sortOrder, setSortOrder] = useState("product-asc");
  const [publicationFilter, setPublicationFilter] = useState(initialStatusFilter);
  const [tagFilter, setTagFilter] = useState("all");
  const [isFormOpen, setIsFormOpen] = useState(false);
  const [editingProduct, setEditingProduct] = useState(null);
  const [isLoadingProduct, setIsLoadingProduct] = useState(false);
  const [isSaving, setIsSaving] = useState(false);
  const [form, setForm] = useState(initialForm);
  const [tagDraft, setTagDraft] = useState("");
  const [imageUrlDraft, setImageUrlDraft] = useState("");
  const [formError, setFormError] = useState("");

  const loadProducts = useCallback(async (signal) => {
    try {
      const [items, loadedCategories] = await Promise.all([
        listAdminProducts({ signal }),
        listAdminCategories({ signal }),
      ]);
      setLoadError("");
      setProducts(items.map(mapListItem));
      setCategories(loadedCategories);
    } catch (error) {
      if (error?.name === "AbortError") return;
      setLoadError(error?.message || "Products could not be loaded. Check your connection and try again.");
      setProducts([]);
    } finally {
      if (!signal?.aborted) setIsLoading(false);
    }
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    const signal = controller.signal;

    Promise.all([
      listAdminProducts({ signal }),
      listAdminCategories({ signal }),
    ])
      .then(([items, loadedCategories]) => {
        if (signal.aborted) return;
        setLoadError("");
        setProducts(items.map(mapListItem));
        setCategories(loadedCategories);
      })
      .catch((error) => {
        if (signal.aborted || error?.name === "AbortError") return;
        setLoadError(error?.message || "Products could not be loaded. Check your connection and try again.");
        setProducts([]);
      })
      .finally(() => {
        if (!signal.aborted) setIsLoading(false);
      });

    return () => controller.abort();
  }, []);

  const categoryOptions = useMemo(() => {
    const bySlug = new Map();
    categories.forEach((category) => {
      if (category?.slug) bySlug.set(category.slug, category);
    });
    products.forEach((product) => {
      if (product.categorySlug && !bySlug.has(product.categorySlug)) {
        bySlug.set(product.categorySlug, {
          id: product.categoryId,
          slug: product.categorySlug,
          name: product.categoryName,
        });
      }
    });
    return [...bySlug.values()].sort((left, right) => String(left.name).localeCompare(String(right.name)));
  }, [categories, products]);

  const visibleProducts = useMemo(() => {
    const normalizedSearch = search.trim().toLowerCase();
    const filteredProducts = products.filter((product) => {
      const matchesCategory = collectionFilter === "all" || product.categorySlug === collectionFilter;
      const matchesStatus = publicationFilter === "all" || product.publicationStatus === publicationFilter;
      const matchesTag = tagFilter === "all" || product.tags.some((tag) => tag.toLowerCase() === tagFilter.toLowerCase());
      const matchesInventory = inventoryFilter === "all"
        || (inventoryFilter === "low" && isProductLowStock(product))
        || (inventoryFilter === "out" && isProductOutOfStock(product));
      const matchesSearch = !normalizedSearch
        || `${product.title} ${product.brand || ""} ${product.categoryName || ""} ${product.tags.join(" ")}`.toLowerCase().includes(normalizedSearch);
      return matchesCategory && matchesStatus && matchesTag && matchesInventory && matchesSearch;
    });

    return filteredProducts.sort((left, right) => {
      if (sortOrder.startsWith("product")) {
        const titleOrder = String(left.title || "").localeCompare(String(right.title || ""));
        return sortOrder === "product-desc" ? -titleOrder : titleOrder;
      }
      const stockOrder = inventoryTotalForSort(left) - inventoryTotalForSort(right);
      if (stockOrder !== 0) return sortOrder === "inventory-desc" ? -stockOrder : stockOrder;
      return String(left.title || "").localeCompare(String(right.title || ""));
    });
  }, [products, search, collectionFilter, publicationFilter, tagFilter, inventoryFilter, sortOrder]);

  const availableProductTags = useMemo(
    () => [...new Set(products.flatMap((product) => product.tags))].sort(),
    [products]
  );
  const pageCount = Math.max(1, Math.ceil(visibleProducts.length / PRODUCTS_PER_PAGE));
  const displayedPage = Math.min(currentPage, pageCount);
  const paginatedProducts = visibleProducts.slice(
    (displayedPage - 1) * PRODUCTS_PER_PAGE,
    displayedPage * PRODUCTS_PER_PAGE
  );
  const firstVisibleProduct = visibleProducts.length === 0 ? 0 : (displayedPage - 1) * PRODUCTS_PER_PAGE + 1;
  const lastVisibleProduct = Math.min(displayedPage * PRODUCTS_PER_PAGE, visibleProducts.length);

  const openCreateForm = () => {
    const firstCategory = categoryOptions[0];
    setEditingProduct(null);
    setForm({
      ...initialForm,
      categoryId: firstCategory?.id ?? "",
      categorySlug: firstCategory?.slug ?? "",
      brand: "Kemra",
    });
    setTagDraft("");
    setImageUrlDraft("");
    setFormError(categoryOptions.length ? "" : "The backend has no categories. Create a category before adding a product.");
    setNotice("");
    setIsFormOpen(true);
  };

  const openEditForm = async (product) => {
    setNotice("");
    setLoadError("");
    setIsLoadingProduct(true);
    try {
      const detail = await getAdminProduct(product.id);
      if (detail.hasVariants) {
        setNotice("This product has variants. Variant products are not editable through the simple-product flow in this phase.");
        return;
      }
      setEditingProduct(detail);
      setForm(formFromDetail(detail));
      setTagDraft("");
      setImageUrlDraft("");
      setFormError("");
      setIsFormOpen(true);
    } catch (error) {
      setLoadError(error?.message || "The product could not be loaded.");
    } finally {
      setIsLoadingProduct(false);
    }
  };

  const closeForm = () => {
    if (isSaving) return;
    setIsFormOpen(false);
    setEditingProduct(null);
    setFormError("");
    setImageUrlDraft("");
    setTagDraft("");
  };

  const handleSubmit = async (event) => {
    event.preventDefault();
    setFormError("");
    setNotice("");

    const categoryId = Number(form.categoryId);
    if (!Number.isInteger(categoryId) || categoryId <= 0) {
      setFormError("Choose a product category. The current catalog model requires one.");
      return;
    }

    const title = form.title.trim();
    if (!title) {
      setFormError("Product name is required.");
      return;
    }

    const description = sanitizeDescriptionHtml(form.description);
    const descriptionPlainText = descriptionText(description);
    const isPublished = form.publicationStatus === "published";
    if (isPublished && !descriptionPlainText) {
      setFormError("A published product needs a non-empty description.");
      return;
    }

    const price = Number(form.price);
    if (form.price === "" || !Number.isFinite(price) || price < 0 || (isPublished && price <= 0)) {
      setFormError(isPublished ? "A published product needs a selling price greater than zero." : "Enter a valid non-negative selling price.");
      return;
    }

    const compareAtPrice = form.compareAtPrice === "" ? null : Number(form.compareAtPrice);
    if (compareAtPrice != null && (!Number.isFinite(compareAtPrice) || compareAtPrice <= price)) {
      setFormError("The compare-at price must be higher than the selling price.");
      return;
    }

    const costPerItem = form.costPerItem === "" ? null : Number(form.costPerItem);
    if (costPerItem != null && (!Number.isFinite(costPerItem) || costPerItem < 0)) {
      setFormError("Cost per item must be zero or higher.");
      return;
    }

    const stock = form.stock === "" ? null : Number(form.stock);
    if (stock != null && (!Number.isInteger(stock) || stock < 0)) {
      setFormError("Stock must be a whole number of pieces, such as 0, 1, 2, or 3.");
      return;
    }
    if (isPublished && stock == null) {
      setFormError("A published product needs an explicit stock quantity.");
      return;
    }

    if (isPublished && form.images.length === 0) {
      setFormError("A published product needs at least one primary image URL.");
      return;
    }
    if (form.images.some((image) => !isHttpImageUrl(image))) {
      setFormError("Every product image must be an absolute http or https URL.");
      return;
    }

    const seoHandle = form.seoHandle.trim();
    if (seoHandle && !/^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(seoHandle)) {
      setFormError("Use lowercase English letters, numbers, and hyphens in the product URL handle.");
      return;
    }

    const tags = [...new Set(form.tags.map((tag) => tag.trim()).filter(Boolean))];
    if (tags.some((tag) => tag.length > 255)) {
      setFormError("Each product tag can be up to 255 characters.");
      return;
    }
    if (tags.join(", ").length > 2000) {
      setFormError("Product tags are too long. The backend limit is 2,000 characters.");
      return;
    }

    const payload = {
      title,
      categoryId,
      audienceId: Number(form.audienceId),
      price,
      compareAtPrice,
      costPerItem,
      brand: form.brand.trim() || null,
      description: description || null,
      seoTitle: form.seoTitle.trim() || null,
      seoDescription: form.seoDescription.trim() || null,
      seoHandle: seoHandle || null,
      publicationStatus: form.publicationStatus,
      tags: tags.length ? tags.join(", ") : null,
      images: form.images,
      inventoryQuantity: stock,
    };

    setIsSaving(true);
    try {
      if (editingProduct) {
        await updateAdminProduct(editingProduct.id, payload, editingProduct.etag);
        setNotice("Product changes saved to the Admin API.");
      } else {
        await createAdminProduct(payload);
        setNotice("Product created in the Admin API.");
      }
      setIsFormOpen(false);
      setEditingProduct(null);
      setIsLoading(true);
      await loadProducts();
    } catch (error) {
      setFormError(error?.message || "The product could not be saved.");
    } finally {
      setIsSaving(false);
    }
  };

  const handleArchive = async (product) => {
    if (product.publicationStatus === "archived") return;
    if (!window.confirm(`Archive “${product.title}”? It will be removed from the storefront.`)) return;

    setNotice("");
    setLoadError("");
    try {
      const detail = await getAdminProduct(product.id);
      if (!detail.etag) throw new Error("The product version could not be read. Reload and try again.");
      await archiveAdminProduct(product.id, detail.etag);
      setNotice("Product archived in the Admin API.");
      setIsLoading(true);
      await loadProducts();
    } catch (error) {
      setLoadError(error?.message || "The product could not be archived.");
    }
  };

  const updateForm = (event) => {
    const { name, value } = event.target;
    if (name === "stock" && value !== "" && !/^\d+$/.test(value)) return;
    setForm((current) => {
      const nextForm = { ...current, [name]: value };
      if (name === "categoryId") {
        const category = categoryOptions.find((item) => String(item.id) === String(value));
        nextForm.categorySlug = category?.slug || "";
      }
      if (name === "audienceId") {
        nextForm.audienceCode = AUDIENCES.find((audience) => String(audience.id) === String(value))?.code || "NotSpecified";
      }
      return nextForm;
    });
  };

  const addImageUrl = () => {
    const value = imageUrlDraft.trim();
    if (!value) return;
    if (form.images.length >= 6) {
      setFormError("A product can have up to 6 images.");
      return;
    }
    if (!isHttpImageUrl(value)) {
      setFormError("Enter a valid http or https image URL without credentials.");
      return;
    }
    if (form.images.includes(value)) {
      setFormError("This image is already in the gallery.");
      return;
    }
    setForm((current) => ({ ...current, images: [...current.images, value] }));
    setImageUrlDraft("");
    setFormError("");
  };

  const reorderImage = (imageIndex, destination) => {
    setForm((current) => {
      if (destination < 0 || destination >= current.images.length) return current;
      const images = [...current.images];
      const [image] = images.splice(imageIndex, 1);
      images.splice(destination, 0, image);
      return { ...current, images };
    });
  };

  const removeImage = (imageIndex) => {
    setForm((current) => ({
      ...current,
      images: current.images.filter((_, index) => index !== imageIndex),
    }));
  };

  const addTag = () => {
    const incomingTags = tagDraft.split(",").map((tag) => tag.trim()).filter(Boolean);
    if (!incomingTags.length) return;
    if (incomingTags.some((tag) => tag.length > 255)) {
      setFormError("Each product tag can be up to 255 characters.");
      return;
    }
    const nextTags = [...form.tags];
    incomingTags.forEach((tag) => {
      if (!nextTags.some((existingTag) => existingTag.toLowerCase() === tag.toLowerCase())) nextTags.push(tag);
    });
    if (nextTags.join(", ").length > 2000) {
      setFormError("Product tags are too long. The backend limit is 2,000 characters.");
      return;
    }
    setForm((current) => ({ ...current, tags: nextTags }));
    setTagDraft("");
    setFormError("");
  };

  const removeTag = (tagToRemove) => {
    setForm((current) => ({ ...current, tags: current.tags.filter((tag) => tag !== tagToRemove) }));
  };

  const profit = profitMetrics(form.price, form.costPerItem);

  return (
    <div className="admin-products-page">
      <header className="admin-products-heading">
        <div>
          <Link className="admin-products-back" to="/admin"><FiArrowLeft aria-hidden="true" /> Overview</Link>
          <p className="admin-eyebrow">Catalog management</p>
          <h1>Products</h1>
          <p>Manage simple products through the KEMRA Admin API.</p>
        </div>
        <div className="admin-products-heading-actions">
          <Link className="admin-products-inventory-link" to="/admin/inventory"><FiPackage aria-hidden="true" /> Inventory</Link>
          <button className="admin-products-add" type="button" onClick={openCreateForm}>
            <FiPlus aria-hidden="true" /> Add product
          </button>
        </div>
      </header>

      <div className="admin-products-notice" role="note">
        Product changes are saved to the KEMRA Admin API. Image files are not uploaded in this phase; add direct image URLs instead.
      </div>
      {notice && <p className="admin-products-feedback" role="status">{notice}</p>}

      <section className="admin-products-panel" aria-label="Product catalog">
        {inventoryFilter !== "all" && (
          <div className="admin-products-inventory-notice" role="status">
            <div>
              <strong>{inventoryFilter === "low" ? "Low stock" : "Out of stock"}</strong>
              <span>{inventoryFilter === "low"
                ? `Products with product-level stock from 1 to ${getLowStockThreshold()} pieces.`
                : "Products with no product-level stock remaining."}</span>
            </div>
            <button
              type="button"
              onClick={() => {
                setCurrentPage(1);
                setSearchParams({}, { replace: true });
                setPublicationFilter("all");
              }}
            >
              Clear filter
            </button>
          </div>
        )}

        <div className="admin-products-toolbar">
          <label className="admin-products-search">
            <FiSearch aria-hidden="true" />
            <span className="visually-hidden">Search products</span>
            <input value={search} onChange={(event) => { setCurrentPage(1); setSearch(event.target.value); }} placeholder="Search products" />
          </label>
          <label className="admin-products-filter">
            <span className="visually-hidden">Filter by category</span>
            <select value={collectionFilter} onChange={(event) => { setCurrentPage(1); setCollectionFilter(event.target.value); }}>
              <option value="all">All categories</option>
              {categoryOptions.map((category) => <option value={category.slug} key={category.slug}>{category.name}</option>)}
            </select>
          </label>
          <label className="admin-products-filter">
            <span className="visually-hidden">Filter by publication status</span>
            <select
              value={publicationFilter}
              onChange={(event) => {
                setCurrentPage(1);
                setPublicationFilter(event.target.value);
                const nextParams = new URLSearchParams(searchParams);
                if (event.target.value === "all") nextParams.delete("status");
                else nextParams.set("status", event.target.value);
                setSearchParams(nextParams, { replace: true });
              }}
            >
              <option value="all">All statuses</option>
              <option value="draft">Draft</option>
              <option value="published">Published</option>
              <option value="archived">Archived</option>
            </select>
          </label>
          <label className="admin-products-filter">
            <span className="visually-hidden">Filter by product tag</span>
            <select value={tagFilter} onChange={(event) => { setCurrentPage(1); setTagFilter(event.target.value); }}>
              <option value="all">All tags</option>
              {availableProductTags.map((tag) => <option value={tag} key={tag}>{tag}</option>)}
            </select>
          </label>
          <label className="admin-products-filter">
            <span className="visually-hidden">Filter by inventory</span>
            <select
              value={inventoryFilter}
              onChange={(event) => {
                setCurrentPage(1);
                const nextParams = new URLSearchParams(searchParams);
                if (event.target.value === "all") nextParams.delete("inventory");
                else nextParams.set("inventory", event.target.value);
                setSearchParams(nextParams, { replace: true });
              }}
            >
              <option value="all">All inventory</option>
              <option value="low">Low stock (1–{getLowStockThreshold()})</option>
              <option value="out">Out of stock</option>
            </select>
          </label>
          <label className="admin-products-filter admin-products-sort">
            <span className="visually-hidden">Sort products</span>
            <select value={sortOrder} onChange={(event) => { setCurrentPage(1); setSortOrder(event.target.value); }}>
              <option value="product-asc">Product (A–Z)</option>
              <option value="product-desc">Product (Z–A)</option>
              <option value="inventory-asc">Inventory (ascending)</option>
              <option value="inventory-desc">Inventory (descending)</option>
            </select>
          </label>
          <span className="admin-products-count">{visibleProducts.length} products</span>
        </div>

        {loadError && (
          <div className="admin-products-error" role="alert">
            <p>{loadError}</p>
            <button type="button" onClick={() => { setIsLoading(true); setLoadError(''); loadProducts(); }}>Try again</button>
          </div>
        )}

        {isLoading ? (
          <p className="admin-products-state" role="status">Loading catalog…</p>
        ) : visibleProducts.length === 0 ? (
          <p className="admin-products-state">No products match this search.</p>
        ) : (
          <div className="admin-products-table-wrap">
            <table className="admin-products-table">
              <thead>
                <tr><th scope="col">Product</th><th scope="col">Category</th><th scope="col">Price</th><th scope="col">Stock</th><th scope="col">Status</th><th scope="col"><span className="visually-hidden">Actions</span></th></tr>
              </thead>
              <tbody>
                {paginatedProducts.map((product) => {
                  const isLowStock = isProductLowStock(product);
                  const isOutOfStock = isProductOutOfStock(product);
                  return (
                    <tr key={product.id}>
                      <td className="admin-products-table__product-cell">
                        <div className="admin-product-cell">
                          {product.primaryImageUrl
                            ? <img src={product.primaryImageUrl} alt="" loading="lazy" />
                            : <span className="admin-product-cell__placeholder" aria-hidden="true" />}
                          <span>
                            <strong>{product.title}</strong>
                            <small>{product.audienceCode || product.brand || "Kemra"}{product.hasVariants ? " · Variant product" : ""}</small>
                          </span>
                        </div>
                      </td>
                      <td data-label="Category">{product.categoryName}</td>
                      <td data-label="Price">${Number(product.price).toFixed(2)}</td>
                      <td data-label="Stock">
                        <span className={`admin-stock-pill${isOutOfStock ? " is-empty" : isLowStock ? " is-low" : ""}`}>
                          {product.inventoryQuantity ?? "—"}
                        </span>
                        {product.reservedQuantity > 0 && <small className="admin-stock-details">Reserved: {product.reservedQuantity}</small>}
                        {isOutOfStock && <small className="admin-stock-details is-empty">Out of stock</small>}
                        {!isOutOfStock && isLowStock && <small className="admin-stock-details is-low">Restock soon</small>}
                      </td>
                      <td data-label="Status">
                        <span className={`admin-product-status is-${product.publicationStatus}`}>
                          {STATUS_LABELS[product.publicationStatus] || product.publicationStatus}
                        </span>
                      </td>
                      <td className="admin-products-table__actions" data-label="Actions">
                        <div className="admin-product-actions">
                          <button
                            type="button"
                            aria-label={`Edit ${product.title}`}
                            onClick={() => openEditForm(product)}
                            disabled={isLoadingProduct || product.hasVariants}
                            title={product.hasVariants ? "Variant products are not editable in this phase" : "Edit product"}
                          >
                            <FiEdit2 aria-hidden="true" />
                          </button>
                          <button
                            type="button"
                            aria-label={`Archive ${product.title}`}
                            onClick={() => handleArchive(product)}
                            disabled={product.publicationStatus === "archived"}
                            title={product.publicationStatus === "archived" ? "Already archived" : "Archive product"}
                          >
                            <FiArchive aria-hidden="true" />
                          </button>
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
        {!isLoading && visibleProducts.length > 0 && <nav className="admin-products-pagination" aria-label="Product list pages">
          <span>Showing {firstVisibleProduct}–{lastVisibleProduct} of {visibleProducts.length} products</span>
          <div className="admin-products-pagination__controls">
            <button type="button" disabled={displayedPage <= 1} onClick={() => setCurrentPage(displayedPage - 1)}>Previous</button>
            <span>Page {displayedPage} of {pageCount}</span>
            <button type="button" disabled={displayedPage >= pageCount} onClick={() => setCurrentPage(displayedPage + 1)}>Next</button>
          </div>
        </nav>}
      </section>

      {isFormOpen && (
        <div className="admin-product-form-backdrop" onMouseDown={(event) => {
          if (event.target === event.currentTarget) closeForm();
        }}>
          <section className="admin-product-form-dialog" role="dialog" aria-modal="true" aria-labelledby="admin-product-form-title">
            <header>
              <div><p className="admin-eyebrow">Catalog item</p><h2 id="admin-product-form-title">{editingProduct ? "Edit product" : "Add product"}</h2></div>
              <button className="admin-product-form-close" type="button" onClick={closeForm} aria-label="Close form" disabled={isSaving}>×</button>
            </header>
            <form onSubmit={handleSubmit}>
              <label className="admin-form-field admin-form-field--full">
                <span>Product category</span>
                <select name="categoryId" value={form.categoryId} onChange={updateForm} required disabled={!categoryOptions.length}>
                  <option value="">Select a category</option>
                  {categoryOptions.map((category) => <option value={category.id} key={category.id}>{category.name}</option>)}
                </select>
                <small>The current catalog model requires a category. A category-free product needs a separate database decision.</small>
              </label>

              <label className="admin-form-field admin-form-field--full"><span>Product name</span><input name="title" value={form.title} onChange={updateForm} required maxLength={256} /></label>
              <label className="admin-form-field admin-form-field--full">
                <span>Product status</span>
                <select name="publicationStatus" value={form.publicationStatus} onChange={updateForm}>
                  <option value="draft">Draft · hidden from customers</option>
                  <option value="published">Published · visible in the storefront</option>
                  <option value="archived">Archived · removed from the storefront</option>
                </select>
                <small>Published products require a description, image URL, selling price, and stock quantity.</small>
              </label>

              <div className="admin-form-grid">
                <label className="admin-form-field"><span>Audience</span><select name="audienceId" value={form.audienceId} onChange={updateForm}>{AUDIENCES.map((audience) => <option value={audience.id} key={audience.code}>{audience.label}</option>)}</select></label>
                <div className="admin-form-field admin-form-field--full">
                  <span>Product tags</span>
                  <div className="admin-tags-entry">
                    <input list="admin-product-tag-suggestions" value={tagDraft} onChange={(event) => setTagDraft(event.target.value)} onKeyDown={(event) => { if (event.key === "Enter") { event.preventDefault(); addTag(); } }} placeholder="Enter tags separated by commas" aria-label="Enter product tags" />
                    <datalist id="admin-product-tag-suggestions">{availableProductTags.map((tag) => <option value={tag} key={tag} />)}</datalist>
                    <button type="button" onClick={addTag} disabled={!tagDraft.trim()}>Add tag</button>
                  </div>
                  <small>Tags are stored by the Admin API as a comma-separated value. Up to 2,000 characters total.</small>
                  {form.tags.length > 0 && <div className="admin-product-tags" aria-label="Added product tags">{form.tags.map((tag) => <span className="admin-product-tag" key={tag}>{tag}<button type="button" aria-label={`Remove tag ${tag}`} onClick={() => removeTag(tag)}>×</button></span>)}</div>}
                </div>

                <label className="admin-form-field"><span>Price ($)</span><input name="price" type="number" min="0" step="0.01" value={form.price} onChange={updateForm} required /></label>
                <label className="admin-form-field"><span>Compare-at price ($)</span><input name="compareAtPrice" type="number" min={Number(form.price) + 0.01} step="0.01" value={form.compareAtPrice} onChange={updateForm} placeholder="Optional original price" /><small>Must be higher than the selling price.</small></label>
                <label className="admin-form-field"><span>Cost per item ($)</span><input name="costPerItem" type="number" min="0" step="0.01" value={form.costPerItem} onChange={updateForm} placeholder="Optional internal cost" /></label>
                <div className="admin-form-field"><span>Profit and margin</span>{profit ? <p className="admin-profit-preview">${profit.profit.toFixed(2)} profit · {profit.margin == null ? "—" : `${profit.margin.toFixed(1)}%`} margin</p> : <p className="admin-profit-preview is-empty">Enter a cost to calculate.</p>}</div>
                <label className="admin-form-field"><span>Stock (whole pieces)</span><input name="stock" type="number" min="0" step="1" value={form.stock} onChange={updateForm} required={form.publicationStatus === "published"} /><small>Product-level stock (`VariantId = null`). Published products require an explicit value.</small></label>
              </div>

              <div className="admin-form-field admin-form-field--full">
                <span>Product images</span>
                <small className="admin-image-upload-hint">Add up to 6 direct image URLs. The first image is the primary image. File upload is not available in this phase.</small>
                <div className="admin-image-url-row">
                  <input aria-label="Direct image URL" type="url" value={imageUrlDraft} onChange={(event) => setImageUrlDraft(event.target.value)} onKeyDown={(event) => { if (event.key === "Enter") { event.preventDefault(); addImageUrl(); } }} placeholder="Paste a direct image URL (https://…)" />
                  <button type="button" onClick={addImageUrl} disabled={form.images.length >= 6}>Add URL</button>
                </div>
                {form.images.length > 0 ? (
                  <div className="admin-product-gallery__grid">
                    {form.images.map((image, index) => (
                      <article className={`admin-product-gallery__item${index === 0 ? " is-main" : ""}`} key={`${image.slice(0, 40)}-${index}`}>
                        <img src={image} alt={`Product view ${index + 1}`} />
                        {index === 0 && <span className="admin-product-gallery__badge"><FiStar aria-hidden="true" /> Main image</span>}
                        <div className="admin-product-gallery__controls">
                          {index !== 0 && <button type="button" title="Set as main image" aria-label={`Set image ${index + 1} as main image`} onClick={() => reorderImage(index, 0)}><FiStar aria-hidden="true" /></button>}
                          <button type="button" title="Move earlier" aria-label={`Move image ${index + 1} earlier`} disabled={index === 0} onClick={() => reorderImage(index, index - 1)}><FiArrowLeft aria-hidden="true" /></button>
                          <button type="button" title="Move later" aria-label={`Move image ${index + 1} later`} disabled={index === form.images.length - 1} onClick={() => reorderImage(index, index + 1)}><FiArrowRight aria-hidden="true" /></button>
                          <button type="button" title="Remove image" aria-label={`Remove image ${index + 1}`} onClick={() => removeImage(index)}><FiTrash2 aria-hidden="true" /></button>
                        </div>
                      </article>
                    ))}
                  </div>
                ) : <p className="admin-product-gallery__empty">No product images added yet.</p>}
              </div>

              <label className="admin-form-field admin-form-field--full">
                <span>Description</span>
                <ProductDescriptionEditor value={form.description} onChange={(description) => setForm((current) => ({ ...current, description }))} maxLength={4000} />
                <small>Formatting is stored as safe rich text. The server removes scripts, styles, and unsupported markup.</small>
              </label>

              <details className="admin-product-seo admin-form-field--full">
                <summary><span><strong>Search engine listing</strong><small>Preview and edit how this product may appear in search results.</small></span></summary>
                <div className="admin-product-seo-preview" aria-live="polite">
                  <span>{window.location.origin}/products/{form.seoHandle.trim() || generatedProductHandle(form.title) || "product"}</span>
                  <strong>{form.seoTitle.trim() || form.title.trim() || "Product title"}</strong>
                  <p>{form.seoDescription.trim() || descriptionText(form.description) || "Add a product description to preview the search result."}</p>
                </div>
                <div className="admin-form-grid">
                  <label className="admin-form-field admin-form-field--full"><span>Page title</span><input name="seoTitle" value={form.seoTitle} onChange={updateForm} maxLength={70} placeholder={form.title || "Product title"} /><small>{form.seoTitle.length}/70 characters</small></label>
                  <label className="admin-form-field admin-form-field--full"><span>Meta description</span><textarea name="seoDescription" rows="3" value={form.seoDescription} onChange={updateForm} maxLength={160} placeholder={descriptionText(form.description) || "Briefly describe this product"} /><small>{form.seoDescription.length}/160 characters</small></label>
                  <label className="admin-form-field admin-form-field--full"><span>URL handle</span><div className="admin-product-seo-handle"><span>/products/</span><input name="seoHandle" value={form.seoHandle} onChange={updateForm} maxLength={255} pattern="[a-z0-9]+(-[a-z0-9]+)*" placeholder={generatedProductHandle(form.title) || "product"} /><small>Use lowercase English letters, numbers, and hyphens. Leave empty to use the product title.</small></div></label>
                </div>
                <p className="admin-product-seo-note">This is a search preview only. The handle is saved through the Admin API; storefront routing is outside this phase.</p>
              </details>

              {formError && <p className="admin-product-form-error" role="alert">{formError}</p>}
              <p className="admin-product-form-hint">Simple products use product-level price and stock. Variant editing is not part of this phase.</p>
              <footer>
                <button className="admin-product-form-cancel" type="button" onClick={closeForm} disabled={isSaving}>Cancel</button>
                <button className="admin-product-form-save" type="submit" disabled={isSaving}>{isSaving ? "Saving…" : editingProduct ? "Save changes" : "Add product"}</button>
              </footer>
            </form>
          </section>
        </div>
      )}
    </div>
  );
}

export default AdminProductsPage;
