import { useCallback, useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { FiArrowDown, FiArrowLeft, FiArrowUp, FiEye, FiEyeOff, FiPlus, FiSave, FiTrash2 } from "react-icons/fi";
import {
  createAdminCollection,
  deleteAdminCollection,
  listAdminCollections,
  listCollectionProducts,
  setCollectionProducts,
  updateAdminCollection,
} from "../../services/adminCollections";
import { listAllAdminProducts } from "../../services/adminProducts";
import { listAdminMedia, uploadAdminMedia } from "../../services/adminMedia";
import "./AdminCollectionsPage.css";

function slugify(value) {
  return String(value || "").normalize("NFD").replace(/[̀-ͯ]/g, "").toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "").slice(0, 128);
}

function emptyCollection() {
  return { name: "", slug: "", description: "", position: 0, navigationEnabled: true, homeEnabled: true, imageMediaAssetId: null, imageUrl: "" };
}

function toPayload(c) {
  return {
    slug: (c.slug || slugify(c.name)).trim().toLowerCase(),
    name: (c.name || "").trim(),
    description: (c.description || "").trim() || null,
    position: Number(c.position) || 0,
    navigationEnabled: Boolean(c.navigationEnabled),
    homeEnabled: Boolean(c.homeEnabled),
    imageMediaAssetId: c.imageMediaAssetId ? Number(c.imageMediaAssetId) : null,
  };
}

function AdminCollectionsPage() {
  const [collections, setCollections] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [draft, setDraft] = useState(emptyCollection());
  const [isAdding, setIsAdding] = useState(false);
  const [media, setMedia] = useState([]);
  const [savingId, setSavingId] = useState(null);
  const [allProducts, setAllProducts] = useState([]);
  const [linkedByCollection, setLinkedByCollection] = useState({});
  const [linkingId, setLinkingId] = useState(null);

  const load = useCallback(async () => {
    setLoading(true); setError("");
    try { setCollections(await listAdminCollections()); }
    catch (e) { setError(e.message || "Collections could not be loaded."); }
    finally { setLoading(false); }
  }, []);

  useEffect(() => { queueMicrotask(() => load()); }, [load]);
  useEffect(() => { listAdminMedia({ pageSize: 24 }).then((d) => setMedia(d.items || [])).catch(() => {}); }, []);
  useEffect(() => { listAllAdminProducts().then(setAllProducts).catch(() => {}); }, []);

  const updateLocal = (id, changes) => setCollections((cur) => cur.map((c) => (c.id === id ? { ...c, ...changes } : c)));

  const persist = async (c) => {
    setSavingId(c.id ?? "new"); setError(""); setNotice("");
    try {
      if (c.id == null) { await createAdminCollection(toPayload(c)); setNotice("Collection created."); }
      else { await updateAdminCollection(c.id, toPayload(c)); setNotice("Collection saved."); }
      await load();
    } catch (e) { setError(e.message || "Collection could not be saved."); }
    finally { setSavingId(null); }
  };

  const move = async (index, direction) => {
    const next = [...collections]; const j = index + direction;
    if (j < 0 || j >= next.length) return;
    [next[index], next[j]] = [next[j], next[index]];
    const renumbered = next.map((c, i) => ({ ...c, position: i }));
    setCollections(renumbered);
    try { await Promise.all(renumbered.map((c) => updateAdminCollection(c.id, toPayload(c)))); setNotice("Order saved."); }
    catch (e) { setError(e.message || "Order could not be saved."); await load(); }
  };

  const remove = async (c) => {
    if (!window.confirm(`Delete collection "${c.name}"?`)) return;
    setError(""); setNotice("");
    try { await deleteAdminCollection(c.id); setNotice("Collection deleted."); await load(); }
    catch (e) { setError(e.message || "Collection could not be deleted."); }
  };

  const openLinking = async (c) => {
    setLinkingId(c.id);
    try { const linked = await listCollectionProducts(c.id); setLinkedByCollection((cur) => ({ ...cur, [c.id]: linked.map((p) => p.productId) })); }
    catch (e) { setError(e.message || "Linked products could not be loaded."); }
  };

  const toggleProduct = (c, productId) => {
    setLinkedByCollection((cur) => {
      const current = cur[c.id] || [];
      const next = current.includes(productId) ? current.filter((id) => id !== productId) : [...current, productId];
      return { ...cur, [c.id]: next };
    });
  };

  const saveLinks = async (c) => {
    try { await setCollectionProducts(c.id, linkedByCollection[c.id] || []); setNotice("Product links saved."); }
    catch (e) { setError(e.message || "Product links could not be saved."); }
  };

  return (
    <div className="admin-collections-page">
      <Link className="admin-collections-back" to="/admin"><FiArrowLeft aria-hidden="true" /> Admin overview</Link>
      <header className="admin-collections-heading">
        <div>
          <p className="admin-eyebrow">Catalog organization</p>
          <h1>Marketing Collections</h1>
          <p>Merchandising groups (Best Sellers, New Arrivals, Featured, Summer…). Separate from Departments. Backend-driven.</p>
        </div>
        <button className="admin-collections-save" type="button" onClick={() => { setIsAdding(true); setDraft(emptyCollection()); }}><FiPlus aria-hidden="true" /> New collection</button>
      </header>

      {notice && <p className="admin-collections-feedback" role="status">{notice}</p>}
      {error && <p className="admin-collections-error" role="alert">{error}</p>}

      {isAdding && (
        <article className="admin-collection-card">
          <CollectionEditor value={draft} onChange={setDraft} media={media} saving={savingId === "new"}
            onSave={async () => { await persist({ ...draft, id: null }); setIsAdding(false); }} onCancel={() => setIsAdding(false)}
            onUpload={async (file) => { try { const a = await uploadAdminMedia(file); setDraft((cur) => ({ ...cur, imageMediaAssetId: a.id, imageUrl: a.url })); } catch (e) { setError(e.message); } }} />
        </article>
      )}

      {loading ? <p>Loading collections…</p> : null}
      {!loading && collections.length === 0 && !isAdding ? <p>No collections yet.</p> : null}

      <section className="admin-collections-list" aria-label="Marketing collections">
        {collections.map((c, index) => (
          <article className="admin-collection-card" key={c.id}>
            <CollectionEditor value={c} onChange={(changes) => updateLocal(c.id, changes)} media={media} saving={savingId === c.id}
              onSave={() => persist(c)} onCancel={load}
              onUpload={async (file) => { try { const a = await uploadAdminMedia(file); updateLocal(c.id, { imageMediaAssetId: a.id, imageUrl: a.url }); } catch (e) { setError(e.message); } }} />
            <div className="admin-collection-card__order" aria-label={`Order controls for ${c.name}`}>
              <button type="button" aria-label={`Move ${c.name} up`} disabled={index === 0} onClick={() => move(index, -1)}><FiArrowUp aria-hidden="true" /></button>
              <button type="button" aria-label={`Move ${c.name} down`} disabled={index === collections.length - 1} onClick={() => move(index, 1)}><FiArrowDown aria-hidden="true" /></button>
              <button type="button" aria-label={c.homeEnabled ? `Hide ${c.name} from home` : `Show ${c.name} on home`} onClick={() => persist({ ...c, homeEnabled: !c.homeEnabled })}>{c.homeEnabled ? <FiEye aria-hidden="true" /> : <FiEyeOff aria-hidden="true" />}</button>
              <button type="button" aria-label={`Save ${c.name}`} onClick={() => persist(c)}><FiSave aria-hidden="true" /></button>
              <button type="button" aria-label={`Delete ${c.name}`} onClick={() => remove(c)}><FiTrash2 aria-hidden="true" /></button>
            </div>

            <div className="admin-collection-products">
              <button type="button" onClick={() => (linkingId === c.id ? setLinkingId(null) : openLinking(c))}>{linkingId === c.id ? "Hide products" : "Link products"}</button>
              {linkingId === c.id && (
                <div>
                  <ul>
                    {allProducts.map((p) => (
                      <li key={p.id}>
                        <label>
                          <input type="checkbox" checked={(linkedByCollection[c.id] || []).includes(p.id)} onChange={() => toggleProduct(c, p.id)} />
                          {p.title}
                        </label>
                      </li>
                    ))}
                  </ul>
                  <button type="button" onClick={() => saveLinks(c)}>Save product links</button>
                </div>
              )}
            </div>
          </article>
        ))}
      </section>
    </div>
  );
}

function CollectionEditor({ value, onChange, media, saving, onSave, onCancel, onUpload }) {
  const set = (k, v) => onChange({ ...value, [k]: v });
  return (
    <div className="admin-collection-card__settings">
      {value.imageUrl ? <img src={value.imageUrl} alt="" style={{ width: 96, height: 64, objectFit: "cover", borderRadius: 8 }} /> : null}
      <label className="admin-collection-name"><span>Name</span><input value={value.name} maxLength={128} onChange={(e) => set("name", e.target.value)} /></label>
      <label className="admin-collection-name"><span>Slug</span><input value={value.slug} maxLength={128} onChange={(e) => set("slug", slugify(e.target.value))} /></label>
      <label className="admin-collection-name"><span>Description</span><textarea value={value.description || ""} maxLength={4000} onChange={(e) => set("description", e.target.value)} rows={2} /></label>
      <label className="admin-collection-name"><span>Image</span>
        <select value={value.imageMediaAssetId ?? ""} onChange={(e) => { const m = media.find((x) => String(x.id) === e.target.value); set("imageMediaAssetId", e.target.value ? Number(e.target.value) : null); set("imageUrl", m?.url || ""); }}>
          <option value="">No image</option>
          {media.map((m) => <option key={m.id} value={m.id}>{m.altText || m.url}</option>)}
        </select>
      </label>
      <label className="admin-collection-toggle"><span>Upload image</span><input type="file" accept="image/png,image/jpeg,image/gif,image/webp" onChange={(e) => onUpload?.(e.target.files?.[0])} /></label>
      <label className="admin-collection-name"><span>Order</span><input type="number" min="0" value={value.position ?? 0} onChange={(e) => set("position", Number(e.target.value) || 0)} /></label>
      <label className="admin-collection-toggle"><input type="checkbox" checked={Boolean(value.navigationEnabled)} onChange={(e) => set("navigationEnabled", e.target.checked)} /><span>Show in navigation</span></label>
      <label className="admin-collection-toggle"><input type="checkbox" checked={Boolean(value.homeEnabled)} onChange={(e) => set("homeEnabled", e.target.checked)} /><span>Show on home</span></label>
      <div><button type="button" disabled={saving} onClick={onSave}>{saving ? "Saving…" : "Save"}</button>{onCancel && <button type="button" onClick={onCancel}>Cancel</button>}</div>
    </div>
  );
}

export default AdminCollectionsPage;
