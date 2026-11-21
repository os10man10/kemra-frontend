import { useEffect, useMemo, useState } from "react";
import { Link } from "react-router-dom";
import { FiArrowLeft, FiEdit2, FiPackage, FiSearch } from "react-icons/fi";
import { getAdminCollections } from "./adminCollections";
import { adjustAdminInventory, getInventoryHistory, getLowStockThreshold } from "./adminCatalog";
import { getProducts } from "../../services/products";
import "./AdminInventoryPage.css";

function inventoryRows(products, collections) {
  return products.flatMap((product) => {
    const collectionName = collections.find((collection) => collection.slug === product.storeCollection)?.name
      || product.storeCollection
      || "—";
    const variants = Array.isArray(product.variants) ? product.variants : [];
    const stockRows = variants.length ? variants : [null];

    return stockRows.map((variant, index) => {
      const optionLabel = variant
        ? Object.entries(variant.options || {}).map(([key, value]) => `${key}: ${value}`).join(" · ") || `Option ${index + 1}`
        : "Default inventory";
      const rawQuantity = variant ? variant.stock : product.stock;
      const quantity = rawQuantity === "" || rawQuantity == null || !Number.isFinite(Number(rawQuantity))
        ? null
        : Number(rawQuantity);

      return {
        id: `${product.id}-${variant?.id || "default"}`,
        productId: String(product.id),
        variantId: variant?.id ?? null,
        title: product.title || "Untitled product",
        optionLabel,
        collectionName,
        sku: String(variant?.sku || product.sku || "").trim(),
        quantity,
      };
    });
  });
}

function AdminInventoryPage() {
  const [collections] = useState(() => getAdminCollections());
  const [products, setProducts] = useState([]);
  const [search, setSearch] = useState("");
  const [collectionFilter, setCollectionFilter] = useState("all");
  const [stockFilter, setStockFilter] = useState("all");
  const [sortOrder, setSortOrder] = useState("product-asc");
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState("");
  const [retryToken, setRetryToken] = useState(0);
  const [inventoryHistory, setInventoryHistory] = useState(() => getInventoryHistory());
  const [adjustmentRow, setAdjustmentRow] = useState(null);
  const [adjustmentQuantity, setAdjustmentQuantity] = useState("");
  const [adjustmentReason, setAdjustmentReason] = useState("");
  const [adjustmentNote, setAdjustmentNote] = useState("");
  const [adjustmentError, setAdjustmentError] = useState("");
  const [isSavingAdjustment, setIsSavingAdjustment] = useState(false);
  const [notice, setNotice] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    getProducts({ signal: controller.signal, includeUnpublished: true })
      .then((catalog) => {
        if (!controller.signal.aborted) setProducts(catalog);
      })
      .catch((error) => {
        if (!controller.signal.aborted && error.name !== "AbortError") {
          setLoadError("Inventory could not be loaded. Check your connection and try again.");
          setProducts([]);
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) setIsLoading(false);
      });
    return () => controller.abort();
  }, [retryToken]);

  const rows = useMemo(() => inventoryRows(products, collections), [products, collections]);
  const threshold = getLowStockThreshold();
  const visibleRows = useMemo(() => {
    const query = search.trim().toLowerCase();
    const filtered = rows.filter((row) => {
      const matchesSearch = !query || `${row.title} ${row.optionLabel} ${row.sku}`.toLowerCase().includes(query);
      const matchesCollection = collectionFilter === "all" || row.collectionName === collectionFilter;
      const matchesStock = stockFilter === "all"
        || (stockFilter === "low" && row.quantity !== null && row.quantity > 0 && row.quantity <= threshold)
        || (stockFilter === "out" && row.quantity === 0);
      return matchesSearch && matchesCollection && matchesStock;
    });

    return filtered.sort((left, right) => {
      if (sortOrder.startsWith("product")) {
        const titleOrder = `${left.title} ${left.optionLabel}`.localeCompare(`${right.title} ${right.optionLabel}`);
        return sortOrder === "product-desc" ? -titleOrder : titleOrder;
      }
      if (sortOrder.startsWith("sku")) {
        const skuOrder = left.sku.localeCompare(right.sku);
        return sortOrder === "sku-desc" ? -skuOrder : skuOrder;
      }
      if (left.quantity === null) return right.quantity === null ? 0 : 1;
      if (right.quantity === null) return -1;
      const leftQuantity = left.quantity;
      const rightQuantity = right.quantity;
      return sortOrder === "quantity-desc" ? rightQuantity - leftQuantity : leftQuantity - rightQuantity;
    });
  }, [rows, search, collectionFilter, stockFilter, sortOrder, threshold]);

  const lowStockCount = rows.filter((row) => row.quantity !== null && row.quantity > 0 && row.quantity <= threshold).length;
  const outOfStockCount = rows.filter((row) => row.quantity === 0).length;

  const openAdjustment = (row) => {
    setAdjustmentRow(row);
    setAdjustmentQuantity(String(row.quantity ?? ""));
    setAdjustmentReason("");
    setAdjustmentNote("");
    setAdjustmentError("");
  };

  const closeAdjustment = () => {
    if (isSavingAdjustment) return;
    setAdjustmentRow(null);
    setAdjustmentError("");
  };

  const saveAdjustment = (event) => {
    event.preventDefault();
    if (!adjustmentRow) return;
    setAdjustmentError("");
    setIsSavingAdjustment(true);
    try {
      const product = products.find((item) => String(item.id) === adjustmentRow.productId);
      if (!product) throw new Error("The product is no longer available. Reload inventory and try again.");
      const updatedProduct = adjustAdminInventory({
        product,
        variantId: adjustmentRow.variantId,
        quantity: adjustmentQuantity,
        reason: adjustmentReason,
        note: adjustmentNote,
      });
      setProducts((current) => current.map((item) => String(item.id) === String(updatedProduct.id) ? updatedProduct : item));
      setInventoryHistory(getInventoryHistory());
      setNotice(`${adjustmentRow.title} inventory updated in this browser preview.`);
      setAdjustmentRow(null);
    } catch (error) {
      setAdjustmentError(error.message || "The inventory quantity could not be saved.");
    } finally {
      setIsSavingAdjustment(false);
    }
  };

  return (
    <div className="admin-inventory-page">
      <div className="admin-inventory-breadcrumbs">
        <Link to="/admin"><FiArrowLeft aria-hidden="true" /> Overview</Link>
        <span>/</span>
        <Link to="/admin/products">Products</Link>
        <span>/</span>
        <span>Inventory</span>
      </div>

      <header className="admin-inventory-heading">
        <div>
          <p className="admin-eyebrow">Catalog management</p>
          <h1>Inventory</h1>
          <p>Review stock by product option, SKU, and quantity.</p>
        </div>
        <span className="admin-inventory-count"><FiPackage aria-hidden="true" /> {rows.length} items</span>
      </header>

      <p className="admin-inventory-note">Preview mode: quantities are demo data saved in this browser. This view uses one stock quantity per product option; locations and reserved or incoming quantities are not connected.</p>
      {notice && <p className="admin-inventory-notice" role="status">{notice}</p>}

      <section className="admin-inventory-panel" aria-label="Inventory list">
        <div className="admin-inventory-summary">
          <span><strong>{rows.length}</strong><small>inventory items</small></span>
          <span className={lowStockCount ? "is-attention" : ""}><strong>{lowStockCount}</strong><small>low stock · 1–{threshold}</small></span>
          <span className={outOfStockCount ? "is-empty" : ""}><strong>{outOfStockCount}</strong><small>out of stock</small></span>
        </div>

        <div className="admin-inventory-toolbar">
          <label className="admin-inventory-search">
            <FiSearch aria-hidden="true" />
            <span className="admin-inventory-visually-hidden">Search inventory</span>
            <input type="search" value={search} onChange={(event) => setSearch(event.target.value)} placeholder="Search product, option, or SKU" />
          </label>
          <label className="admin-inventory-filter">
            <span className="admin-inventory-visually-hidden">Filter by collection</span>
            <select value={collectionFilter} onChange={(event) => setCollectionFilter(event.target.value)}>
              <option value="all">All collections</option>
              {collections.map((collection) => <option value={collection.name} key={collection.slug}>{collection.name}</option>)}
            </select>
          </label>
          <label className="admin-inventory-filter">
            <span className="admin-inventory-visually-hidden">Filter by stock status</span>
            <select value={stockFilter} onChange={(event) => setStockFilter(event.target.value)}>
              <option value="all">All stock</option>
              <option value="low">Low stock</option>
              <option value="out">Out of stock</option>
            </select>
          </label>
          <label className="admin-inventory-filter admin-inventory-sort">
            <span className="admin-inventory-visually-hidden">Sort inventory</span>
            <select value={sortOrder} onChange={(event) => setSortOrder(event.target.value)}>
              <option value="product-asc">Product (A–Z)</option>
              <option value="product-desc">Product (Z–A)</option>
              <option value="sku-asc">SKU (A–Z)</option>
              <option value="sku-desc">SKU (Z–A)</option>
              <option value="quantity-asc">Quantity (low to high)</option>
              <option value="quantity-desc">Quantity (high to low)</option>
            </select>
          </label>
        </div>

        {loadError && <div className="admin-inventory-error" role="alert"><p>{loadError}</p><button type="button" onClick={() => { setIsLoading(true); setLoadError(""); setRetryToken((current) => current + 1); }}>Try again</button></div>}
        {isLoading ? <p className="admin-inventory-state" role="status">Loading inventory…</p>
          : visibleRows.length === 0 ? <p className="admin-inventory-state">No inventory items match these filters.</p>
            : <div className="admin-inventory-table-wrap">
              <table className="admin-inventory-table">
                <thead><tr><th scope="col">Product</th><th scope="col">Collection</th><th scope="col">SKU</th><th scope="col">Quantity</th><th scope="col">Status</th><th scope="col">Actions</th></tr></thead>
                <tbody>{visibleRows.map((row) => {
                  const status = row.quantity === null ? "Not tracked" : row.quantity === 0 ? "Out of stock" : row.quantity <= threshold ? "Low stock" : "In stock";
                  const statusClass = row.quantity === null ? "is-untracked" : row.quantity === 0 ? "is-empty" : row.quantity <= threshold ? "is-low" : "";
                  return <tr key={row.id}>
                    <td data-label="Product"><strong>{row.title}</strong><small>{row.optionLabel}</small></td>
                    <td data-label="Collection">{row.collectionName}</td>
                    <td data-label="SKU">{row.sku || "—"}</td>
                    <td data-label="Quantity"><strong className={`admin-inventory-quantity ${statusClass}`}>{row.quantity ?? "—"}</strong></td>
                    <td data-label="Status"><span className={`admin-inventory-status ${statusClass}`}>{status}</span></td>
                    <td data-label="Actions"><button
                      className="admin-inventory-edit"
                      type="button"
                      disabled={row.quantity === null || isLoading}
                      onClick={() => openAdjustment(row)}
                      aria-label={`Adjust quantity for ${row.title}, ${row.optionLabel}`}
                      title={row.quantity === null ? "Inventory is not tracked for this item" : "Adjust quantity"}
                    ><FiEdit2 aria-hidden="true" /><span>Adjust</span></button></td>
                  </tr>;
                })}</tbody>
              </table>
            </div>}
      </section>

      <section className="admin-inventory-activity" aria-labelledby="admin-inventory-activity-title">
        <header><div><p className="admin-eyebrow">Stock changes</p><h2 id="admin-inventory-activity-title">Recent adjustments</h2></div><span>{inventoryHistory.length} saved in this browser</span></header>
        {inventoryHistory.length === 0 ? <p className="admin-inventory-state">No stock adjustments have been recorded yet.</p> : <div className="admin-inventory-activity-list">
          {inventoryHistory.slice(0, 8).map((entry) => <article key={entry.id}>
            <div className="admin-inventory-activity-product"><strong>{entry.productTitle}</strong><small>{entry.option}</small></div>
            <div className="admin-inventory-activity-quantity"><strong>{entry.previousStock} → {entry.nextStock}</strong><small>{entry.change > 0 ? `+${entry.change}` : entry.change} pieces</small></div>
            <div className="admin-inventory-activity-reason"><strong>{entry.reason}</strong>{entry.note && <small>{entry.note}</small>}</div>
            <time dateTime={entry.createdAt}>{new Date(entry.createdAt).toLocaleString()}</time>
          </article>)}
        </div>}
      </section>

      {adjustmentRow && <div className="admin-inventory-dialog-backdrop" onMouseDown={(event) => {
        if (event.target === event.currentTarget) closeAdjustment();
      }}>
        <section className="admin-inventory-dialog" role="dialog" aria-modal="true" aria-labelledby="admin-inventory-dialog-title">
          <header><div><p className="admin-eyebrow">Inventory adjustment</p><h2 id="admin-inventory-dialog-title">Adjust quantity</h2></div><button type="button" onClick={closeAdjustment} disabled={isSavingAdjustment} aria-label="Close">×</button></header>
          <div className="admin-inventory-dialog-product"><strong>{adjustmentRow.title}</strong><span>{adjustmentRow.optionLabel}</span><small>SKU: {adjustmentRow.sku || "—"} · Current quantity: {adjustmentRow.quantity}</small></div>
          <form onSubmit={saveAdjustment}>
            <label><span>New quantity</span><input type="number" min="0" step="1" required value={adjustmentQuantity} onChange={(event) => setAdjustmentQuantity(event.target.value)} autoFocus /></label>
            <label><span>Reason</span><select required value={adjustmentReason} onChange={(event) => setAdjustmentReason(event.target.value)}><option value="">Choose a reason</option><option value="Inventory correction">Inventory correction</option><option value="Inventory count">Inventory count</option><option value="Received">Received</option><option value="Return restock">Return restock</option><option value="Damaged">Damaged</option><option value="Theft or loss">Theft or loss</option><option value="Promotion or donation">Promotion or donation</option><option value="Other">Other</option></select></label>
            <label><span>Note <small>(optional)</small></span><textarea rows="3" maxLength="160" value={adjustmentNote} onChange={(event) => setAdjustmentNote(event.target.value)} placeholder="Add a short note about this adjustment" /></label>
            {adjustmentError && <p className="admin-inventory-dialog-error" role="alert">{adjustmentError}</p>}
            <p className="admin-inventory-dialog-hint">This demo adjustment is saved in this browser and added to inventory activity. It does not update a real store or database.</p>
            <footer><button type="button" onClick={closeAdjustment} disabled={isSavingAdjustment}>Cancel</button><button type="submit" disabled={isSavingAdjustment}>{isSavingAdjustment ? "Saving…" : "Save adjustment"}</button></footer>
          </form>
        </section>
      </div>}
    </div>
  );
}

export default AdminInventoryPage;
