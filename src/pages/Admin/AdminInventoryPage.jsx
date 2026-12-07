import { useCallback, useEffect, useMemo, useState } from "react";
import { Link } from "react-router-dom";
import { FiArrowLeft, FiEdit2, FiPackage, FiSearch, FiX } from "react-icons/fi";
import { listAdminDepartments } from "../../services/adminDepartments";
import { getLowStockThreshold } from "./adminCatalog";
import { adjustAdminInventory, listAdminInventoryMovements, listAllAdminProducts } from "../../services/adminProducts";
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
      const rawReserved = variant ? variant.reservedQuantity : product.reservedQuantity;
      const quantity = rawQuantity === "" || rawQuantity == null || !Number.isFinite(Number(rawQuantity))
        ? null
        : Number(rawQuantity);
      const reservedQuantity = rawReserved == null ? (quantity === null ? null : 0) : Number(rawReserved);

      return {
        id: `${product.id}-${variant?.id || "default"}`,
        productId: String(product.id),
        variantId: variant?.id ?? null,
        inventoryETag: variant?.inventoryETag || product.inventoryETag || null,
        title: product.title || "Untitled product",
        optionLabel,
        collectionName,
        sku: String(variant?.sku || product.sku || "").trim(),
        quantity,
        reservedQuantity,
        availableQuantity: quantity == null || reservedQuantity == null ? null : Math.max(0, quantity - reservedQuantity),
      };
    });
  });
}

function mapAdminInventoryProduct(item) {
  return {
    ...item,
    storeCollection: item.categorySlug,
    stock: item.inventoryQuantity,
    variants: (item.variants || []).map((variant) => ({
      ...variant,
      stock: variant.inventoryQuantity,
      reservedQuantity: variant.reservedQuantity,
    })),
  };
}

function AdminInventoryPage() {
  const [collections, setCollections] = useState([]);
  useEffect(() => { listAdminDepartments().then(setCollections).catch(() => {}); }, []);
  const [products, setProducts] = useState([]);
  const [search, setSearch] = useState("");
  const [collectionFilter, setCollectionFilter] = useState("all");
  const [stockFilter, setStockFilter] = useState("all");
  const [sortOrder, setSortOrder] = useState("product-asc");
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState("");
  const [retryToken, setRetryToken] = useState(0);
  const [inventoryHistory, setInventoryHistory] = useState([]);
  const [adjustmentRow, setAdjustmentRow] = useState(null);
  const [adjustmentQuantity, setAdjustmentQuantity] = useState("");
  const [adjustmentReason, setAdjustmentReason] = useState("");
  const [adjustmentNote, setAdjustmentNote] = useState("");
  const [adjustmentError, setAdjustmentError] = useState("");
  const [isSavingAdjustment, setIsSavingAdjustment] = useState(false);
  const [notice, setNotice] = useState("");
  const [selectedRowIds, setSelectedRowIds] = useState([]);
  const [isBulkEditorOpen, setIsBulkEditorOpen] = useState(false);
  const [bulkDrafts, setBulkDrafts] = useState({});
  const [isSavingBulk, setIsSavingBulk] = useState(false);
  const [bulkError, setBulkError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    listAdminInventoryMovements({ signal: controller.signal }).then(setInventoryHistory).catch(() => {});
    listAllAdminProducts({ signal: controller.signal })
      .then((catalog) => {
        if (!controller.signal.aborted) setProducts(catalog.map(mapAdminInventoryProduct));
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

  const loadProducts = useCallback(async () => {
    const controller = new AbortController();
    setIsLoading(true);
    setLoadError("");
    try {
      const catalog = await listAllAdminProducts({ signal: controller.signal });
      if (!controller.signal.aborted) setProducts(catalog.map(mapAdminInventoryProduct));
    } catch {
      if (!controller.signal.aborted) {
        setLoadError("Inventory could not be loaded. Check your connection and try again.");
        setProducts([]);
      }
    } finally {
      if (!controller.signal.aborted) setIsLoading(false);
    }
  }, []);

  const rows = useMemo(() => inventoryRows(products, collections.map((d) => ({ slug: d.slug, name: d.name }))), [products, collections]);
  const threshold = getLowStockThreshold();
  const visibleRows = useMemo(() => {
    const query = search.trim().toLowerCase();
    const filtered = rows.filter((row) => {
      const matchesSearch = !query || `${row.title} ${row.optionLabel} ${row.sku}`.toLowerCase().includes(query);
      const matchesCollection = collectionFilter === "all" || row.collectionName === collectionFilter;
      const matchesStock = stockFilter === "all"
        || (stockFilter === "low" && row.availableQuantity !== null && row.availableQuantity > 0 && row.availableQuantity <= threshold)
        || (stockFilter === "out" && row.availableQuantity === 0);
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

  const lowStockCount = rows.filter((row) => row.availableQuantity !== null && row.availableQuantity > 0 && row.availableQuantity <= threshold).length;
  const outOfStockCount = rows.filter((row) => row.availableQuantity === 0).length;
  const selectedVisibleRows = useMemo(
    () => visibleRows.filter((row) => selectedRowIds.includes(row.id)),
    [visibleRows, selectedRowIds]
  );
  const bulkChanges = useMemo(
    () => selectedVisibleRows.map((row) => {
      const draft = bulkDrafts[row.id] || {};
      const newQuantity = Number(String(draft.quantity ?? "").trim());
      return {
        row,
        oldQuantity: row.quantity,
        newQuantity: Number.isInteger(newQuantity) ? newQuantity : null,
        change: Number.isInteger(newQuantity) ? newQuantity - Number(row.quantity ?? 0) : null,
      };
    }),
    [selectedVisibleRows, bulkDrafts]
  );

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

  const saveAdjustment = async (event) => {
    event.preventDefault();
    if (!adjustmentRow) return;
    setAdjustmentError("");
    setIsSavingAdjustment(true);
    try {
      await adjustAdminInventory([{
        productId: Number(adjustmentRow.productId),
        variantId: adjustmentRow.variantId,
        onHand: Number(adjustmentQuantity),
        reason: adjustmentReason,
        note: adjustmentNote,
        inventoryETag: adjustmentRow.inventoryETag,
      }]);
      await loadProducts();
      setInventoryHistory(await listAdminInventoryMovements());
      setNotice(`${adjustmentRow.title} inventory saved to the Admin API.`);
      setAdjustmentRow(null);
    } catch (error) {
      setAdjustmentError(error.message || "The inventory quantity could not be saved.");
    } finally {
      setIsSavingAdjustment(false);
    }
  };

  const allVisibleSelected = visibleRows.length > 0 && visibleRows.every((row) => selectedRowIds.includes(row.id));

  const toggleSelectAll = () => {
    const ids = visibleRows.map((row) => row.id);
    const everySelected = ids.length > 0 && ids.every((id) => selectedRowIds.includes(id));
    setSelectedRowIds((current) => (everySelected
      ? current.filter((id) => !ids.includes(id))
      : [...new Set([...current, ...ids])]));
  };

  const toggleSelectRow = (rowId) => {
    setSelectedRowIds((current) => (current.includes(rowId)
      ? current.filter((id) => id !== rowId)
      : [...current, rowId]));
  };

  const openBulkEditor = () => {
    const drafts = {};
    selectedVisibleRows.forEach((row) => {
      drafts[row.id] = {
        quantity: String(row.quantity ?? ""),
        reason: "",
        note: "",
      };
    });
    setBulkDrafts(drafts);
    setBulkError("");
    setIsBulkEditorOpen(true);
  };

  const closeBulkEditor = () => {
    if (isSavingBulk) return;
    setIsBulkEditorOpen(false);
    setBulkError("");
  };

  const updateBulkDraft = (rowId, field, value) => {
    setBulkDrafts((current) => ({
      ...current,
      [rowId]: { ...(current[rowId] || {}), [field]: value },
    }));
  };

  const bulkValidationErrors = () => {
    const errors = [];
    selectedVisibleRows.forEach((row) => {
      const draft = bulkDrafts[row.id] || {};
      const quantityText = String(draft.quantity ?? "").trim();
      if (!/^\d+$/.test(quantityText) || Number(quantityText) < 0) {
        errors.push("Every selected row needs a whole quantity of 0 or more.");
      }
      if (!draft.reason) {
        errors.push("Choose a reason for every selected row.");
      }
      if (String(draft.reason || "").trim() === "Other" && !String(draft.note || "").trim()) {
        errors.push("Add a short note for every row with the reason Other.");
      }
    });
    return errors;
  };

  const saveBulk = async (event) => {
    event.preventDefault();
    setBulkError("");
    const validationErrors = bulkValidationErrors();
    if (selectedVisibleRows.length === 0) {
      setBulkError("No rows are selected.");
      return;
    }
    if (validationErrors.length > 0) {
      setBulkError(validationErrors[0]);
      return;
    }

    const changes = selectedVisibleRows.map((row) => ({
      productId: Number(row.productId),
      variantId: row.variantId,
      onHand: Number(bulkDrafts[row.id]?.quantity),
      reason: bulkDrafts[row.id]?.reason,
      note: bulkDrafts[row.id]?.note,
      inventoryETag: row.inventoryETag,
    }));

    setIsSavingBulk(true);
    try {
      const savedRows = await adjustAdminInventory(changes);
      setInventoryHistory(await listAdminInventoryMovements());
      setIsBulkEditorOpen(false);
      setSelectedRowIds([]);
      await loadProducts();
      setNotice(`Inventory saved to the Admin API for ${savedRows.length} item${savedRows.length === 1 ? "" : "s"}.`);
    } catch (error) {
      setBulkError(error.message || "The inventory changes could not be saved.");
      await loadProducts();
    } finally {
      setIsSavingBulk(false);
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

      <p className="admin-inventory-note">Stock is loaded from and saved to the Admin API. Product options have separate quantities; locations and incoming stock are not configured.</p>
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
          <button type="button" className={`admin-inventory-select-all${allVisibleSelected ? " is-active" : ""}`} onClick={toggleSelectAll} disabled={visibleRows.length === 0}>
            <span className="admin-inventory-visually-hidden">Select all visible rows</span>
            {allVisibleSelected ? "Deselect all" : "Select all"}
          </button>
          <button type="button" className="admin-inventory-bulk-edit" onClick={openBulkEditor} disabled={selectedVisibleRows.length === 0}>
            <FiEdit2 aria-hidden="true" /> <span>Bulk edit</span>
          </button>
          {selectedVisibleRows.length > 0 && (
            <div className="admin-inventory-bulk-bar" role="status">
              <span><strong>{selectedVisibleRows.length}</strong> selected</span>
              <button type="button" onClick={() => setSelectedRowIds([])}>Clear selection</button>
            </div>
          )}
        </div>

        {loadError && <div className="admin-inventory-error" role="alert"><p>{loadError}</p><button type="button" onClick={() => { setIsLoading(true); setLoadError(""); setRetryToken((current) => current + 1); }}>Try again</button></div>}
        {isLoading ? <p className="admin-inventory-state" role="status">Loading inventory…</p>
          : visibleRows.length === 0 ? <p className="admin-inventory-state">No inventory items match these filters.</p>
            : <div className="admin-inventory-table-wrap">
              <table className="admin-inventory-table">
                <thead><tr><th scope="col" className="admin-inventory-check-cell"><input type="checkbox" aria-label="Select all inventory rows" checked={allVisibleSelected} onChange={toggleSelectAll} /></th><th scope="col">Product</th><th scope="col">Collection</th><th scope="col">SKU</th><th scope="col">Quantity</th><th scope="col">Status</th><th scope="col">Actions</th></tr></thead>
                <tbody>{visibleRows.map((row) => {
                  const status = row.availableQuantity === null ? "Not tracked" : row.availableQuantity === 0 ? "Out of stock" : row.availableQuantity <= threshold ? "Low stock" : "In stock";
                  const statusClass = row.availableQuantity === null ? "is-untracked" : row.availableQuantity === 0 ? "is-empty" : row.availableQuantity <= threshold ? "is-low" : "";
                  const isSelected = selectedRowIds.includes(row.id);
                  return <tr key={row.id}>
                    <td data-label="Select" className="admin-inventory-check-cell"><input type="checkbox" aria-label={`Select ${row.title} · ${row.optionLabel}`} checked={isSelected} onChange={() => toggleSelectRow(row.id)} /></td>
                    <td data-label="Product"><strong>{row.title}</strong><small>{row.optionLabel}</small></td>
                    <td data-label="Collection">{row.collectionName}</td>
                    <td data-label="SKU">{row.sku || "—"}</td>
                    <td data-label="Quantity"><strong className={`admin-inventory-quantity ${statusClass}`}>{row.quantity ?? "—"}</strong><small className="admin-inventory-availability">{row.quantity == null ? "Not tracked" : `Reserved ${row.reservedQuantity} · Available ${row.availableQuantity}`}</small></td>
                    <td data-label="Status"><span className={`admin-inventory-status ${statusClass}`}>{status}</span></td>
                    <td data-label="Actions"><button
                      className="admin-inventory-edit"
                      type="button"
                      disabled={isLoading}
                      onClick={() => openAdjustment(row)}
                      aria-label={`Adjust quantity for ${row.title}, ${row.optionLabel}`}
                      title={row.quantity === null ? "Start tracking inventory" : "Adjust quantity"}
                    ><FiEdit2 aria-hidden="true" /><span>Adjust</span></button></td>
                  </tr>;
                })}</tbody>
              </table>
            </div>}
      </section>

      <section className="admin-inventory-activity" aria-labelledby="admin-inventory-activity-title">
        <header><div><p className="admin-eyebrow">Stock changes</p><h2 id="admin-inventory-activity-title">Recent adjustments</h2></div><span>{inventoryHistory.length} saved on the server</span></header>
        {inventoryHistory.length === 0 ? <p className="admin-inventory-state">No stock adjustments have been recorded yet.</p> : <div className="admin-inventory-activity-list">
          {inventoryHistory.slice(0, 8).map((entry) => <article key={entry.id}>
            <div className="admin-inventory-activity-product"><strong>{entry.productTitle}</strong><small>{entry.variantId ? `Variant ${entry.variantId}` : "Product stock"}</small></div>
            <div className="admin-inventory-activity-quantity"><strong>{entry.onHandBefore} → {entry.onHandAfter}</strong><small>{entry.onHandAfter - entry.onHandBefore > 0 ? `+${entry.onHandAfter - entry.onHandBefore}` : entry.onHandAfter - entry.onHandBefore} pieces</small></div>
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

      {isBulkEditorOpen && selectedVisibleRows.length > 0 && (
        <div className="admin-inventory-dialog-backdrop" onMouseDown={(event) => {
          if (event.target === event.currentTarget) closeBulkEditor();
        }}>
          <section className="admin-inventory-dialog admin-inventory-dialog--wide" role="dialog" aria-modal="true" aria-labelledby="admin-inventory-bulk-title">
            <header><div><p className="admin-eyebrow">Mass inventory adjustment</p><h2 id="admin-inventory-bulk-title">Bulk edit quantities</h2></div><button type="button" onClick={closeBulkEditor} disabled={isSavingBulk} aria-label="Close bulk editor"><FiX aria-hidden="true" /></button></header>
            <div className="admin-inventory-dialog-product">
              <strong>{selectedVisibleRows.length} product{selectedVisibleRows.length === 1 ? "" : "s"} selected</strong>
              <small>Set each new quantity, then review the changes below. Changes are saved only after you apply them.</small>
            </div>

            <form onSubmit={saveBulk}>
              {bulkError && <p className="admin-inventory-dialog-error" role="alert">{bulkError}</p>}

              <table className="admin-inventory-dialog-table">
                <thead>
                  <tr>
                    <th>Product</th><th>Old quantity</th><th>New quantity</th><th>Change</th><th>Reason</th><th>Note</th>
                  </tr>
                </thead>
                <tbody>
                  {bulkChanges.map(({ row, oldQuantity, newQuantity, change }) => {
                    const draft = bulkDrafts[row.id] || {};
                    const changeLabel = !Number.isInteger(newQuantity) || change === 0 ? "—" : change > 0 ? `+${change}` : `${change}`;
                    return <tr key={row.id}>
                      <td data-label="Product"><strong>{row.title}</strong><small>{row.optionLabel}</small><span className="admin-inventory-dialog-sku">SKU: {row.sku || "—"}</span></td>
                      <td data-label="Old"><strong>{oldQuantity ?? "—"}</strong></td>
                      <td data-label="New">
                        <input
                          type="number"
                          min="0"
                          step="1"
                          required
                          disabled={isSavingBulk}
                          value={draft.quantity}
                          onChange={(event) => updateBulkDraft(row.id, "quantity", event.target.value)}
                          aria-label={`New quantity for ${row.title}, ${row.optionLabel}`}
                        />
                      </td>
                      <td data-label="Change"><strong className={change > 0 ? "is-up" : change < 0 ? "is-down" : ""}>{changeLabel}</strong></td>
                      <td data-label="Reason">
                        <select required value={draft.reason} disabled={isSavingBulk} onChange={(event) => updateBulkDraft(row.id, "reason", event.target.value)} aria-label={`Reason for ${row.title}`}>
                          <option value="">Choose a reason</option>
                          <option value="Inventory correction">Inventory correction</option>
                          <option value="Inventory count">Inventory count</option>
                          <option value="Received">Received</option>
                          <option value="Return restock">Return restock</option>
                          <option value="Damaged">Damaged</option>
                          <option value="Theft or loss">Theft or loss</option>
                          <option value="Promotion or donation">Promotion or donation</option>
                          <option value="Other">Other</option>
                        </select>
                      </td>
                      <td data-label="Note">
                        <textarea
                          rows="2"
                          maxLength="160"
                          disabled={isSavingBulk}
                          value={draft.note || ""}
                          onChange={(event) => updateBulkDraft(row.id, "note", event.target.value)}
                          placeholder="Optional note"
                          aria-label={`Note for ${row.title}`}
                        />
                      </td>
                    </tr>;
                  })}
                </tbody>
              </table>

              <div className="admin-inventory-review">
                <h3>Review changes before saving</h3>
                <table className="admin-inventory-dialog-table admin-inventory-dialog-table--review">
                  <thead>
                    <tr><th>Product</th><th>Old</th><th>New</th><th>Change</th><th>Reason</th></tr>
                  </thead>
                  <tbody>
                    {bulkChanges.map(({ row, oldQuantity, newQuantity, change }) => {
                      const draft = bulkDrafts[row.id] || {};
                      const changeLabel = !Number.isInteger(newQuantity) ? "—" : change > 0 ? `+${change}` : `${change}`;
                      return <tr key={row.id}>
                        <td><strong>{row.title}</strong><small>{row.optionLabel}</small></td>
                        <td>{oldQuantity ?? "—"}</td>
                        <td>{Number.isInteger(newQuantity) ? newQuantity : "—"}</td>
                        <td><strong className={change > 0 ? "is-up" : change < 0 ? "is-down" : ""}>{changeLabel}</strong></td>
                        <td>{draft.reason || "—"}</td>
                      </tr>;
                    })}
                  </tbody>
                </table>
              </div>

              <p className="admin-inventory-dialog-hint">
                {selectedVisibleRows.length} item{selectedVisibleRows.length === 1 ? "" : "s"} selected. Quantity must be a whole number of 0 or more; each row requires a reason. This demo saves changes in this browser and adds them to inventory activity.
              </p>
              <footer>
                <button type="button" onClick={closeBulkEditor} disabled={isSavingBulk}>Cancel</button>
                <button type="submit" disabled={isSavingBulk}>
                  {isSavingBulk ? "Saving…" : `Apply changes (${selectedVisibleRows.length})`}
                </button>
              </footer>
            </form>
          </section>
        </div>
      )}
    </div>
  );
}

export default AdminInventoryPage;
