import { useEffect, useMemo, useState } from "react";
import { Link } from "react-router-dom";
import { FiEdit2, FiPlus, FiSearch, FiArchive, FiPackage, FiArrowLeft } from "react-icons/fi";
import {
  archiveAdminProduct,
  createAdminProduct,
  getAdminProduct,
  listAdminCategories,
  listAdminProducts,
  updateAdminProduct,
} from "../../services/adminProducts";
import { listAdminMedia, uploadAdminMedia } from "../../services/adminMedia";
import { formatMoney } from "../../money";
import "./AdminProductsWorkspace.css";

const blankForm = () => ({ title: "", categoryId: "", departmentId: "", audienceCategoryId: "", audienceId: 5, brand: "", price: "", compareAtPrice: "", costPerItem: "", inventoryQuantity: "", status: "draft", description: "", tags: "", seoTitle: "", seoDescription: "", seoHandle: "", images: [], optionGroups: [{ label: "", valuesText: "" }], variants: [] });
export const idForAudience = (category) => {
  const text = `${category?.name || ""} ${category?.slug || ""}`.toLowerCase();
  // Women before Men, with English word boundaries: "women" contains the
  // substring "men", and unrelated words like "moment" must not match.
  if (/\bwomen\b|حريمي|نسائي/.test(text)) return 2;
  if (/\bmen\b|رجالي|رجال/.test(text)) return 1;
  if (/kids|children|أطفال|اطفال/.test(text)) return 3;
  if (/mix|unisex|ميكس|مختلط/.test(text)) return 4;
  return 5;
};
const imageOf = (image) => ({ url: image.url || "", mediaAssetId: image.mediaAssetId ?? null, altText: image.altText || "" });
const optionKey = (value) => value.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "");
const optionValueKey = (value) => value.toLowerCase().replace(/\s+/g, "-");
const combinationKey = (options = {}) => JSON.stringify(Object.entries(options).sort(([left], [right]) => left.localeCompare(right)).map(([key, value]) => [key.toLowerCase(), String(value).toLowerCase()]));
// Backend variant IDs are numeric. Unsaved rows need only a stable local key;
// it is never sent as `id`, and existing server IDs remain byte-for-byte unchanged.
const newVariantKey = () => globalThis.crypto?.randomUUID?.() || `variant-${Date.now()}-${Math.random().toString(36).slice(2)}`;

function buildOptionGroups(groups) {
  return groups.map((group, position) => {
    const label = group.label.trim();
    const key = group.key || optionKey(label) || `option-${position + 1}`;
    const values = [...new Set(group.valuesText.split(/[\n,،]+/).map((value) => value.trim()).filter(Boolean))];
    return {
      key, label, position,
      values: values.map((value, valuePosition) => {
        const existing = (group.values || []).find((item) => item.label.toLowerCase() === value.toLowerCase());
        return { value: existing?.value || optionValueKey(value), label: value, position: valuePosition };
      }),
    };
  });
}

function productRows(items, categories = []) {
  return items.map((item) => {
    const category = categories.find((candidate) => String(candidate.id) === String(item.categoryId));
    const parent = category?.parentId == null ? null : categories.find((candidate) => String(candidate.id) === String(category.parentId));
    return {
      ...item,
      categoryPath: category ? (parent ? `${parent.name} › ${category.name}` : category.name) : item.categoryName,
      stock: item.hasVariants ? (item.variants || []).reduce((sum, variant) => sum + (variant.inventoryQuantity || 0), 0) : item.inventoryQuantity,
    };
  });
}

export default function AdminProductsWorkspace() {
  const [products, setProducts] = useState([]);
  const [categories, setCategories] = useState([]);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState("");
  const [debouncedSearch, setDebouncedSearch] = useState("");
  const [status, setStatus] = useState("all");
  const [page, setPage] = useState(1);
  const [pageInfo, setPageInfo] = useState({ page: 1, pageSize: 25, total: 0, totalPages: 0, statusCounts: { published: 0, draft: 0, archived: 0 } });
  const [refreshToken, setRefreshToken] = useState(0);
  const [categoryRetryToken, setCategoryRetryToken] = useState(0);
  const [error, setError] = useState("");
  const [categoryError, setCategoryError] = useState("");
  const [notice, setNotice] = useState("");
  const [formOpen, setFormOpen] = useState(false);
  const [saving, setSaving] = useState(false);
  const [formError, setFormError] = useState("");
  const [optionError, setOptionError] = useState("");
  const [form, setForm] = useState(blankForm);
  const [editing, setEditing] = useState(null);
  const [media, setMedia] = useState([]);
  const [mediaOpen, setMediaOpen] = useState(false);

  useEffect(() => {
    const timeoutId = window.setTimeout(() => setDebouncedSearch(search.trim()), 250);
    return () => window.clearTimeout(timeoutId);
  }, [search]);
  useEffect(() => {
    const c = new AbortController();
    listAdminCategories({ signal: c.signal })
      .then((items) => { if (!c.signal.aborted) { setCategories(items); setCategoryError(""); } })
      .catch((e) => { if (!c.signal.aborted && e?.name !== "AbortError") { setCategories([]); setCategoryError(e?.message || "Departments could not be loaded."); } });
    return () => c.abort();
  }, [categoryRetryToken]);
  useEffect(() => {
    const c = new AbortController();
    listAdminProducts({
      page,
      pageSize: pageInfo.pageSize,
      search: debouncedSearch,
      status: status === "all" ? "" : status,
      signal: c.signal,
    }).then((result) => {
      if (c.signal.aborted) return;
      setProducts(result.items);
      setPageInfo(result);
      setError("");
      if (page > result.totalPages && result.totalPages > 0) setPage(result.totalPages);
      if (result.totalPages === 0 && page !== 1) setPage(1);
    }).catch((e) => {
      if (!c.signal.aborted && e?.name !== "AbortError") setError(e?.message || "Could not load products.");
    }).finally(() => { if (!c.signal.aborted) setLoading(false); });
    return () => c.abort();
  }, [page, pageInfo.pageSize, debouncedSearch, status, refreshToken]);
  useEffect(() => {
    if (!mediaOpen) return;
    const c = new AbortController();
    listAdminMedia({ page: 1, pageSize: 40, signal: c.signal }).then((data) => setMedia(data.items || [])).catch((e) => { if (e?.name !== "AbortError") setFormError(e.message); });
    return () => c.abort();
  }, [mediaOpen]);

  const departments = useMemo(() => categories.filter((c) => c.parentId == null), [categories]);
  const shown = useMemo(() => productRows(products, categories), [products, categories]);
  const patch = (key, value) => setForm((current) => ({ ...current, [key]: value }));

  function startCreate() { setEditing(null); setForm(blankForm()); setFormError(""); setOptionError(""); setNotice(""); setFormOpen(true); }
  async function startEdit(product) {
    setFormError(""); setOptionError(""); setNotice(""); setLoading(true);
    try {
      const detail = await getAdminProduct(product.id);
      const optionGroups = (detail.optionGroups || []).map((group) => ({ ...group, valuesText: group.values.map((value) => value.label).join(", ") }));
      const variants = (detail.variants || []).filter((variant) => {
        if (!optionGroups.length) return true;
        const keys = Object.keys(variant.options || {}).sort();
        return keys.length === optionGroups.length
          && optionGroups.every((group) => keys.includes(group.key)
            && group.values.some((value) => value.value === variant.options?.[group.key]));
      }).map((v) => ({ ...v, optionValue: optionGroups.map((group) => `${group.label}: ${group.values.find((value) => value.value === v.options?.[group.key])?.label || v.options?.[group.key] || ""}`).join(" · "), price: String(v.price), compareAtPrice: v.compareAtPrice == null ? "" : String(v.compareAtPrice), costPerItem: v.costPerItem == null ? "" : String(v.costPerItem), inventoryQuantity: v.inventoryQuantity == null ? "" : String(v.inventoryQuantity), sku: v.sku || "" }));
      const selectedCategory = categories.find((category) => String(category.id) === String(detail.categoryId));
      const departmentId = selectedCategory?.parentId ?? selectedCategory?.id ?? "";
      const audienceCategoryId = selectedCategory?.parentId == null ? "" : String(selectedCategory.id);
      setEditing(detail);
      setForm({ ...blankForm(), title: detail.title || "", categoryId: detail.categoryId == null ? "" : String(detail.categoryId), departmentId: departmentId === "" ? "" : String(departmentId), audienceCategoryId, audienceId: detail.audienceId || 5, brand: detail.brand || "", price: String(detail.price ?? ""), compareAtPrice: detail.compareAtPrice == null ? "" : String(detail.compareAtPrice), costPerItem: detail.costPerItem == null ? "" : String(detail.costPerItem), inventoryQuantity: detail.inventoryQuantity == null ? "" : String(detail.inventoryQuantity), status: detail.publicationStatus || "draft", description: detail.description || "", tags: detail.tags || "", seoTitle: detail.seoTitle || "", seoDescription: detail.seoDescription || "", seoHandle: detail.seoHandle || "", images: (detail.productImages || []).map(imageOf), optionGroups, variants });
      setFormOpen(true);
    } catch (e) { setError(e?.message || "Product could not be opened."); }
    finally { setLoading(false); }
  }

  function generateVariants() {
    const groups = form.optionGroups.map((group, position) => {
      const label = group.label.trim();
      const key = group.key || optionKey(label) || `option-${position + 1}`;
      const values = [...new Set(group.valuesText.split(/[\n,،]+/).map((value) => value.trim()).filter(Boolean))].map((value, valuePosition) => {
        const existing = (group.values || []).find((item) => item.label.toLowerCase() === value.toLowerCase());
        return { value: existing?.value || optionValueKey(value), label: value, position: valuePosition };
      });
      return { key, label, position, values, valuesText: values.map((value) => value.label).join(", ") };
    });
    if (groups.some((group) => !group.label || !group.values.length)) { setOptionError("Fill in both the option type and its values. Use commas between values."); return; }
    if (new Set(groups.map((group) => group.key)).size !== groups.length) { setOptionError("Option types must have different names."); return; }
    if (groups.some((group) => group.values.length > 100)) { setOptionError("Use up to 100 values in each option group."); return; }
    if (groups.some((group) => new Set(group.values.map((value) => value.value.toLowerCase())).size !== group.values.length)) { setOptionError("Remove duplicate values from an option group."); return; }
    const count = groups.reduce((total, group) => total * group.values.length, 1);
    if (count > 500) { setOptionError("These choices create more than 500 combinations. Reduce the values."); return; }
    const combinations = groups.reduce((rows, group) => rows.flatMap((row) => group.values.map((value) => ({ ...row, [group.key]: value.value }))), [{}]);
    setForm((current) => {
      const originalVariants = (editing?.variants || []).map((variant) => ({
        ...variant,
        sku: variant.sku || "",
        price: String(variant.price ?? current.price),
        compareAtPrice: variant.compareAtPrice == null ? "" : String(variant.compareAtPrice),
        costPerItem: variant.costPerItem == null ? "" : String(variant.costPerItem),
        inventoryQuantity: variant.inventoryQuantity == null ? "" : String(variant.inventoryQuantity),
      }));
      const existing = new Map([...originalVariants, ...current.variants].map((variant) => [combinationKey(variant.options), variant]));
      return {
        ...current,
        optionGroups: groups,
        variants: combinations.map((options) => {
          const previous = existing.get(combinationKey(options));
          return {
            ...(previous || {}), _clientId: previous?._clientId ?? newVariantKey(), options,
            optionValue: groups.map((group) => `${group.label}: ${group.values.find((value) => value.value === options[group.key])?.label || options[group.key]}`).join(" · "),
            sku: previous?.sku || "", price: previous?.price || current.price,
            compareAtPrice: previous?.compareAtPrice || "", costPerItem: previous?.costPerItem || "",
            inventoryQuantity: previous?.inventoryQuantity ?? "0", isActive: previous?.isActive ?? true,
          };
        }),
      };
    });
    setOptionError("");
  }

  async function submit(event) {
    event.preventDefault(); setFormError("");
    if (!form.title.trim()) return setFormError("Product name is required.");
    const variantProduct = form.variants.length > 0;
    const activeVariantPrices = form.variants.filter((v) => v.isActive).map((v) => Number(v.price));
    const allVariantPrices = form.variants.map((v) => Number(v.price));
    const price = variantProduct ? Math.min(...(activeVariantPrices.length ? activeVariantPrices : allVariantPrices)) : Number(form.price);
    if (variantProduct && (allVariantPrices.some((value) => !Number.isFinite(value) || value < 0) || (form.status === "published" && (!activeVariantPrices.length || activeVariantPrices.some((value) => value <= 0))))) return setFormError("Keep at least one option available and give every available option a valid price.");
    if (!Number.isFinite(price) || price < 0 || (form.status === "published" && price <= 0)) return setFormError("Enter a valid selling price.");
    if (form.status === "published" && (!form.description.trim() || !form.images.length)) return setFormError("Published products need a description and at least one image.");
    if (!variantProduct && form.inventoryQuantity !== "" && (!Number.isInteger(Number(form.inventoryQuantity)) || Number(form.inventoryQuantity) < 0)) return setFormError("Stock must be a whole number of zero or more.");
    if (variantProduct && form.variants.some((v) => !Number.isFinite(Number(v.price)) || Number(v.price) < 0
      || (v.inventoryQuantity !== "" && (!Number.isInteger(Number(v.inventoryQuantity)) || Number(v.inventoryQuantity) < 0))
      || (form.status === "published" && v.isActive && v.inventoryQuantity === ""))) return setFormError("Each available option needs a valid price and an explicit whole stock quantity before publishing.");
    const images = form.images.map((image, index) => ({ ...(image.mediaAssetId != null ? { mediaAssetId: image.mediaAssetId } : { url: image.url }), altText: image.altText || null, position: index, isPrimary: index === 0 }));
    const payload = {
      title: form.title.trim(), categoryId: form.categoryId ? Number(form.categoryId) : null, audienceId: Number(form.audienceId), price,
      compareAtPrice: variantProduct || form.compareAtPrice === "" ? null : Number(form.compareAtPrice),
      costPerItem: variantProduct || form.costPerItem === "" ? null : Number(form.costPerItem), brand: form.brand.trim() || null, description: form.description.trim() || null,
      seoTitle: form.seoTitle.trim() || null, seoDescription: form.seoDescription.trim() || null, seoHandle: form.seoHandle.trim() || null,
      publicationStatus: form.status, tags: form.tags.trim() || null, productImages: images, inventoryQuantity: variantProduct || form.inventoryQuantity === "" ? null : Number(form.inventoryQuantity),
    };
    const optionGroups = buildOptionGroups(form.optionGroups);
    const variantPayload = form.variants.map((v) => ({ ...(v.id != null ? { id: v.id } : {}), options: v.options, barcode: v.barcode || null, sku: v.sku.trim() || null, price: Number(v.price), compareAtPrice: v.compareAtPrice === "" ? null : Number(v.compareAtPrice), costPerItem: v.costPerItem === "" ? null : Number(v.costPerItem), isActive: Boolean(v.isActive), inventoryQuantity: v.inventoryQuantity === "" ? null : Number(v.inventoryQuantity), ...(v.id != null ? { inventoryETag: v.inventoryETag || null } : {}) }));
    setSaving(true);
    try {
      if (editing) {
        await updateAdminProduct(
          editing.id,
          { ...payload, ...(editing.hasVariants ? { optionGroups, variants: variantPayload } : {}) },
          editing.etag
        );
        setNotice("Product saved.");
      } else {
        await createAdminProduct({ ...payload, ...(variantProduct ? { optionGroups, variants: variantPayload } : {}) });
        setNotice("Product created.");
      }
      setFormOpen(false);
      setEditing(null);
      setPage(1);
      setLoading(true);
      setRefreshToken((current) => current + 1);
    } catch (e) { setFormError(e?.message || "Could not save the product."); }
    finally { setSaving(false); }
  }

  async function archive(product) {
    if (product.publicationStatus === "archived" || !window.confirm(`Archive “${product.title}”?`)) return;
    try { const detail = await getAdminProduct(product.id); await archiveAdminProduct(product.id, detail.etag); setNotice("Product archived."); setLoading(true); setRefreshToken((current) => current + 1); }
    catch (e) { setError(e?.message || "Could not archive product."); }
  }

  async function upload(file) {
    if (!file) return;
    setSaving(true);
    try { const item = await uploadAdminMedia(file); patch("images", [...form.images, { url: item.url, mediaAssetId: item.id, altText: item.altText || "" }]); }
    catch (e) { setFormError(e.message || "Image upload failed."); }
    finally { setSaving(false); }
  }

  return <div className="admin-products-workspace">
    <Link className="apw-back-link" to="/admin"><FiArrowLeft aria-hidden="true" /> Back to admin menu</Link>
    <header className="apw-header"><div><span className="apw-kicker">CATALOG</span><h1>Products</h1><p>Manage products, categories, prices and stock in one place.</p></div><button className="apw-primary" onClick={startCreate} disabled={Boolean(categoryError)} title={categoryError ? "Departments must load before adding a product." : undefined}><FiPlus /> Add product</button></header>
    <section className="apw-summary">
      <div><span>Matching products</span><strong>{pageInfo.total}</strong></div>
      <div><span>Published</span><strong>{pageInfo.statusCounts.published}</strong></div>
      <div><span>Drafts</span><strong>{pageInfo.statusCounts.draft}</strong></div>
      <div><span>Archived</span><strong>{pageInfo.statusCounts.archived}</strong></div>
    </section>
    {categoryError && <div className="apw-error" role="alert">Departments could not be loaded. Products are still shown; add and edit are paused until sections are available.<button onClick={() => setCategoryRetryToken((current) => current + 1)}>Retry departments</button></div>}
    {notice && <p className="apw-notice" role="status">{notice}</p>}
    {error && <div className="apw-error" role="alert">{error}<button onClick={() => { setLoading(true); setRefreshToken((current) => current + 1); }}>Retry products</button></div>}
    <section className="apw-list">
      <div className="apw-toolbar">
        <label><FiSearch /><input value={search} onChange={(event) => { setSearch(event.target.value); setPage(1); setLoading(true); }} placeholder="Search by name, brand or category" /></label>
        <select aria-label="Filter by publication status" value={status} onChange={(event) => { setStatus(event.target.value); setPage(1); setLoading(true); }}>
          <option value="all">All statuses</option><option value="published">Published</option><option value="draft">Draft</option><option value="archived">Archived</option>
        </select>
        <span>{shown.length ? `${(page - 1) * pageInfo.pageSize + 1}–${(page - 1) * pageInfo.pageSize + shown.length} of ${pageInfo.total}` : `${pageInfo.total} products`}</span>
      </div>
      {loading ? <p className="apw-state" role="status">Loading products…</p> : shown.length === 0 ? <div className="apw-empty"><FiPackage /><strong>No products found</strong><span>{categoryError ? "Product results are independent of department data." : "Try another search or status filter."}</span><button onClick={startCreate} disabled={Boolean(categoryError)}>Add first product</button></div> : <div className="apw-table-wrap"><table><thead><tr><th>Product</th><th>Category path</th><th>Price</th><th>Stock</th><th>Status</th><th>Actions</th></tr></thead><tbody>{shown.map((p) => <tr key={p.id}><td><div className="apw-product">{p.primaryImageUrl ? <img src={p.primaryImageUrl} alt="" loading="lazy" /> : <span className="apw-thumb"><FiPackage /></span>}<div><strong>{p.title}</strong><small>{p.brand || "No brand"}{p.hasVariants ? " · Options" : ""}</small></div></div></td><td>{p.categoryPath || "Uncategorized"}</td><td>{formatMoney(p.price)}</td><td>{p.stock ?? "—"}</td><td><span className={`apw-status is-${p.publicationStatus}`}>{p.publicationStatus}</span></td><td><div className="apw-actions"><button title={categoryError ? "Departments must load before editing a product." : "Edit"} aria-label={`Edit ${p.title}`} disabled={Boolean(categoryError)} onClick={() => startEdit(p)}><FiEdit2 /></button><button title="Archive" aria-label={`Archive ${p.title}`} disabled={Boolean(categoryError) || p.publicationStatus === "archived"} onClick={() => archive(p)}><FiArchive /></button></div></td></tr>)}</tbody></table></div>}
      {!loading && pageInfo.totalPages > 1 && <nav className="apw-pagination" aria-label="Product pages"><span>Page {page} of {pageInfo.totalPages}</span><div><button type="button" className="apw-secondary" disabled={page <= 1} onClick={() => { setPage((current) => Math.max(1, current - 1)); setLoading(true); }}>Previous</button><button type="button" className="apw-secondary" disabled={page >= pageInfo.totalPages} onClick={() => { setPage((current) => Math.min(pageInfo.totalPages, current + 1)); setLoading(true); }}>Next</button></div></nav>}
    </section>

    {formOpen && <div className="apw-backdrop" onMouseDown={(e) => { if (e.target === e.currentTarget && !saving) setFormOpen(false); }}><section className="apw-dialog" role="dialog" aria-modal="true" aria-labelledby="apw-title"><header><div><span className="apw-kicker">{editing ? "EDIT PRODUCT" : "NEW PRODUCT"}</span><h2 id="apw-title">{editing ? "Edit product" : "Add a product"}</h2></div><button className="apw-close" type="button" onClick={() => setFormOpen(false)} disabled={saving} aria-label="Close">×</button></header>
      <form onSubmit={submit}><div className="apw-form-scroll">
         {editing?.hasVariants && <p className="apw-callout">You can edit the section, audience, product details and images here. Update saved combinations below; turn off “Available for sale” to retire an option without deleting its order or stock history. You can edit option groups and regenerate combinations below.</p>}
         <section className="apw-section"><h3>1. Section and audience</h3><p>Choose the main section first, then choose who the product is for.</p><label>Main section<select value={form.departmentId} onChange={(e) => { const department = departments.find((item) => String(item.id) === e.target.value); setForm((current) => ({ ...current, departmentId: e.target.value, audienceCategoryId: "", categoryId: department ? String(department.id) : "", audienceId: 5 })); }}><option value="">Choose a main section</option>{departments.map((department) => <option key={department.id} value={department.id}>{department.name}</option>)}</select></label><label>Audience / subcategory<select disabled={!form.departmentId} value={form.audienceCategoryId} onChange={(e) => { const audienceCategory = categories.find((item) => String(item.id) === e.target.value); setForm((current) => ({ ...current, audienceCategoryId: e.target.value, categoryId: e.target.value || current.departmentId, audienceId: audienceCategory ? idForAudience(audienceCategory) : 5 })); }}><option value="">Directly in the main section</option>{categories.filter((item) => String(item.parentId) === String(form.departmentId)).map((audienceCategory) => <option key={audienceCategory.id} value={audienceCategory.id}>{audienceCategory.name}</option>)}</select></label></section>
        <section className="apw-section"><h3>2. Product options, price and stock</h3><p>Options are optional. Leave them empty for one price and one stock count. To make variants, enter the option type and its values below.</p>{(editing?.hasVariants || !editing) ? <><div className="apw-option-guide"><strong>Examples</strong><span>Perfume: <b>Volume</b> → <b>50 ml, 100 ml</b></span><span>Shoes: <b>Size</b> → <b>38, 39, 40</b>; add a second group for <b>Color</b>.</span></div><div className="apw-option-groups">{form.optionGroups.map((group, index) => <div className="apw-option-group" key={index}><div className="apw-option-group-title"><strong>Option group {index + 1}</strong>{form.optionGroups.length > 1 && <button type="button" className="apw-remove-option" onClick={() => { patch("optionGroups", form.optionGroups.filter((_, i) => i !== index)); setOptionError(""); }}>Remove</button>}</div><label>Option type<input aria-label={`Option type ${index + 1}`} value={group.label} onChange={(e) => { patch("optionGroups", form.optionGroups.map((item, i) => i === index ? { ...item, label: e.target.value } : item)); setOptionError(""); }} placeholder="e.g. Size, Color, Volume" /></label><label>Values (separate with commas)<input aria-label={`Values for option ${index + 1}`} value={group.valuesText} onChange={(e) => { patch("optionGroups", form.optionGroups.map((item, i) => i === index ? { ...item, valuesText: e.target.value } : item)); setOptionError(""); }} placeholder="e.g. 38, 39, 40" /></label></div>)}</div><div className="apw-option-actions">{form.optionGroups.length < 3 && <button className="apw-secondary" type="button" onClick={() => { patch("optionGroups", [...form.optionGroups, { label: "", valuesText: "" }]); setOptionError(""); }}>Add another option group</button>}<button className="apw-primary" type="button" onClick={generateVariants}>Generate combinations</button></div>{optionError && <p className="apw-option-error" role="alert">{optionError}</p>}</> : <p className="apw-callout">This simple product uses one price and stock quantity. Convert it to options only when its stock and order history can be migrated safely.</p>}{form.variants.length > 0 ? <div className="apw-variants"><div className="apw-variant-head"><span>Option combination</span><span>SKU</span><span>Price</span><span>Stock</span><span>Sale status</span></div>{form.variants.map((v, i) => <div className={`apw-variant-row${v.isActive ? "" : " is-inactive"}`} key={v.id ?? v._clientId ?? combinationKey(v.options)}><strong>{v.optionValue || Object.values(v.options || {}).join(" · ")}</strong><input aria-label={`SKU ${i + 1}`} placeholder="SKU" value={v.sku} onChange={(e) => patch("variants", form.variants.map((x, ix) => ix === i ? { ...x, sku: e.target.value } : x))} /><input aria-label={`Price ${i + 1}`} type="number" min="0" step="0.01" value={v.price} onChange={(e) => patch("variants", form.variants.map((x, ix) => ix === i ? { ...x, price: e.target.value } : x))} /><input aria-label={`Stock ${i + 1}`} type="number" min="0" step="1" value={v.inventoryQuantity} onChange={(e) => patch("variants", form.variants.map((x, ix) => ix === i ? { ...x, inventoryQuantity: e.target.value } : x))} /><label className="apw-variant-active"><input aria-label={`Available for sale: ${v.optionValue || Object.values(v.options || {}).join(" · ")}`} type="checkbox" checked={Boolean(v.isActive)} onChange={(e) => patch("variants", form.variants.map((x, ix) => ix === i ? { ...x, isActive: e.target.checked } : x))} /><span>{v.isActive ? "Available" : "Retired"}</span></label></div>)}</div> : <><div className="apw-three"><label>Price ($)<input required type="number" min="0" step="0.01" value={form.price} onChange={(e) => patch("price", e.target.value)} /></label><label>Original price ($)<input type="number" min="0" step="0.01" value={form.compareAtPrice} onChange={(e) => patch("compareAtPrice", e.target.value)} /></label><label>Cost ($)<input type="number" min="0" step="0.01" value={form.costPerItem} onChange={(e) => patch("costPerItem", e.target.value)} /></label></div><label>Stock quantity<input type="number" min="0" step="1" value={form.inventoryQuantity} onChange={(e) => patch("inventoryQuantity", e.target.value)} placeholder="Enter pieces on hand" /></label></>}</section>
         <section className="apw-section"><h3>3. Product images</h3><p>The first image is the main product photo; the rest appear in the gallery.</p><div className="apw-image-actions"><label className="apw-secondary apw-file">Upload image<input type="file" accept="image/*" onChange={(e) => upload(e.target.files?.[0])} /></label><button type="button" className="apw-secondary" onClick={() => setMediaOpen((v) => !v)}>Choose from media library</button></div>{form.images.length > 0 && <div className="apw-images">{form.images.map((image, i) => <div key={`${image.mediaAssetId}-${i}`}><img src={image.url} alt="" /><input aria-label={`Image ${i + 1} alt text`} value={image.altText} onChange={(e) => patch("images", form.images.map((x, ix) => ix === i ? { ...x, altText: e.target.value } : x))} placeholder="Image description" />{i === 0 ? <strong>Main image</strong> : <button type="button" onClick={() => patch("images", [image, ...form.images.filter((_, ix) => ix !== i)])}>Make main</button>}<button type="button" onClick={() => patch("images", form.images.filter((_, ix) => ix !== i))}>Remove</button></div>)}</div>}{mediaOpen && <div className="apw-media">{media.map((item) => <button type="button" key={item.id} onClick={() => { if (!form.images.some((x) => x.mediaAssetId === item.id)) patch("images", [...form.images, { url: item.url, mediaAssetId: item.id, altText: item.altText || "" }]); setMediaOpen(false); }}><img src={item.url} alt={item.altText || ""} /></button>)}</div>}</section>
         <section className="apw-section"><h3>4. Description</h3><p>Write a short description customers can read.</p><label>Description<textarea rows="4" value={form.description} onChange={(e) => patch("description", e.target.value)} placeholder="Describe the product" /></label></section>
         <section className="apw-section"><h3>5. Product name</h3><p>Enter the name that will appear on the product card.</p><label>Product name<input autoFocus required maxLength={256} value={form.title} onChange={(e) => patch("title", e.target.value)} placeholder="For example: J’adore" /></label><div className="apw-two"><label>Brand<input maxLength={256} value={form.brand} onChange={(e) => patch("brand", e.target.value)} placeholder="Optional brand" /></label><label>Status<select value={form.status} onChange={(e) => patch("status", e.target.value)}><option value="draft">Draft — hidden from customers</option><option value="published">Published — visible in store</option><option value="archived">Archived</option></select></label></div></section>
         <details className="apw-section apw-advanced"><summary>Optional: tags and search listing</summary><label>Tags<input value={form.tags} onChange={(e) => patch("tags", e.target.value)} placeholder="Separate tags with commas" /></label><div className="apw-two"><label>SEO title<input value={form.seoTitle} onChange={(e) => patch("seoTitle", e.target.value)} /></label><label>URL handle<input value={form.seoHandle} onChange={(e) => patch("seoHandle", e.target.value)} placeholder="product-name" /></label></div><label>SEO description<textarea rows="2" value={form.seoDescription} onChange={(e) => patch("seoDescription", e.target.value)} /></label></details>
        {formError && <p className="apw-form-error" role="alert">{formError}</p>}
      </div><footer><button type="button" className="apw-secondary" disabled={saving} onClick={() => setFormOpen(false)}>Cancel</button><button type="submit" className="apw-primary" disabled={saving}>{saving ? "Saving…" : editing ? "Save product" : "Add product"}</button></footer></form></section></div>}
  </div>;
}
