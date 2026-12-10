import { useCallback, useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { FiArrowDown, FiArrowLeft, FiArrowUp, FiEye, FiEyeOff, FiPlus, FiTrash2 } from "react-icons/fi";
import {
  createAdminDepartment,
  deleteAdminDepartment,
  listAdminDepartments,
  moveRoot,
  saveChangedRoots,
  updateAdminDepartment,
} from "../../services/adminDepartments";
import "./AdminCollectionsPage.css";

function slugify(value) {
  const normalized = String(value || "").trim().replace(/[أإآ]/g, "ا").replace(/ى/g, "ي").replace(/ة/g, "ه");
  const audienceSlugs = { "رجالي": "men", "حريمي": "women", "نسائي": "women", "اطفال": "kids", "ميكس": "mix" };
  if (audienceSlugs[normalized]) return audienceSlugs[normalized];
  const arabic = { ا:"a", أ:"a", إ:"e", آ:"aa", ب:"b", ت:"t", ث:"th", ج:"g", ح:"h", خ:"kh", د:"d", ذ:"z", ر:"r", ز:"z", س:"s", ش:"sh", ص:"s", ض:"d", ط:"t", ظ:"z", ع:"a", غ:"gh", ف:"f", ق:"q", ك:"k", ل:"l", م:"m", ن:"n", ه:"h", و:"w", ي:"y", ى:"a", ة:"a" };
  return normalized
    .normalize("NFD").replace(/[̀-ͯ]/g, "").toLowerCase()
    .replace(/[\u0600-\u06ff]/g, (letter) => arabic[letter] || "")
    .replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "").slice(0, 128);
}

function toPayload(d) {
  return {
    slug: (d.slug || slugify(d.name)).trim().toLowerCase(),
    name: (d.name || "").trim(),
    position: Number(d.position) || 0,
    isVisible: Boolean(d.isVisible),
    isComingSoon: Boolean(d.isComingSoon),
    showOnHome: d.parentId == null,
    parentId: d.parentId ? Number(d.parentId) : null,
    imageMediaAssetId: d.imageMediaAssetId ? Number(d.imageMediaAssetId) : null,
    description: (d.description || "").trim() || null,
  };
}

function emptyDepartment() {
  return { name: "", slug: "", description: "", childCategories: [], position: 0, isVisible: true, isComingSoon: false, showOnHome: true, parentId: null, imageMediaAssetId: null, imageUrl: "" };
}

const blankChild = () => ({ name: "", slug: "" });

function AdminDepartmentsPage() {
  const [departments, setDepartments] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [draft, setDraft] = useState(emptyDepartment());
  const [isAdding, setIsAdding] = useState(false);
  const [editingIds, setEditingIds] = useState(() => new Set());
  const [newChildNames, setNewChildNames] = useState({});

  const [savingId, setSavingId] = useState(null);
  const [isMoving, setIsMoving] = useState(false);

  const load = useCallback(async () => {
    setLoading(true); setError("");
    try { setDepartments(await listAdminDepartments()); return true; }
    catch (e) { setError(e.message || "Departments could not be loaded."); return false; }
    finally { setLoading(false); }
  }, []);

  useEffect(() => { queueMicrotask(() => load()); }, [load]);

  const updateLocal = (id, changes) => setDepartments((cur) => cur.map((d) => (d.id === id ? { ...d, ...changes } : d)));

  const persist = async (d) => {
    setSavingId(d.id ?? "new"); setError(""); setNotice("");
    try {
      if (d.id == null) { await createAdminDepartment(toPayload(d)); setNotice("Department created."); }
      else { await updateAdminDepartment(d.id, toPayload(d)); setNotice("Department saved."); }
      await load();
      return true;
    } catch (e) { setError(e.message || "Department could not be saved."); }
    finally { setSavingId(null); }
    return false;
  };

  const saveEdit = async (department) => {
    if (await persist(department)) {
      setEditingIds((current) => { const next = new Set(current); next.delete(department.id); return next; });
    }
  };

  const cancelEdit = (id) => {
    setEditingIds((current) => { const next = new Set(current); next.delete(id); return next; });
    load();
  };

  const addSubcategory = async (parent) => {
    const name = (newChildNames[parent.id] || "").trim();
    if (!name) return;
    setSavingId(`child-${parent.id}`); setError(""); setNotice("");
    try {
      const siblings = departments.filter((item) => item.parentId === parent.id);
      const baseSlug = `${parent.slug}-${slugify(name)}`.slice(0, 128).replace(/-+$/, "");
      await createAdminDepartment({
        slug: baseSlug, name, position: siblings.length, isVisible: true,
        isComingSoon: false, showOnHome: false, parentId: parent.id,
        imageMediaAssetId: null, description: null,
      });
      setNewChildNames((current) => ({ ...current, [parent.id]: "" }));
      setNotice(`Subcategory “${name}” added to ${parent.name}.`);
      await load();
    } catch (e) { setError(e.message || "Subcategory could not be added."); }
    finally { setSavingId(null); }
  };

  const createDepartmentTree = async () => {
    setSavingId("new"); setError(""); setNotice("");
    let created = false;
    try {
      const nextPosition = departments.filter((department) => department.parentId == null)
        .reduce((maximum, department) => Math.max(maximum, department.position ?? 0), -1) + 1;
      const root = await createAdminDepartment(toPayload({ ...draft, parentId: null, position: nextPosition }));
      created = true;
      const parentId = root?.id ?? root?.Id;
      if (!parentId && draft.childCategories.some((child) => child.name.trim())) {
        throw new Error("The section was created, but its subcategory links could not be confirmed. Reload and check the section before retrying.");
      }
      const children = draft.childCategories.filter((child) => child.name.trim());
      for (const [position, child] of children.entries()) {
        const childSlug = `${draft.slug || slugify(draft.name)}-${slugify(child.name)}`.slice(0, 128);
        await createAdminDepartment({
          slug: childSlug.trim().toLowerCase(),
          name: child.name.trim(), position, isVisible: true, isComingSoon: false,
          showOnHome: false, parentId, imageMediaAssetId: null, description: null,
        });
      }
      setNotice(`Section created with ${children.length} subcategories.`);
      setIsAdding(false);
      await load();
      return true;
    } catch (e) {
      setError(created ? `The section was created, but not all subcategories were saved. ${e.message || "Reload and finish adding them."}` : (e.message || "Section could not be saved."));
      await load();
      return false;
    } finally { setSavingId(null); }
  };

  // Roots only, addressed by id. Saves sequentially; on failure it tries to
  // compensate already-saved roots, then reloads from the server and keeps
  // an explicit message. The two updates are not atomic on the server, so a
  // failed compensation may leave a partial save (stated, never hidden).
  const move = async (id, direction) => {
    if (isMoving) return;
    const result = moveRoot(departments, id, direction);
    if (!result) return;
    const originalsById = new Map(departments.map((d) => [d.id, d]));
    setIsMoving(true);
    setDepartments(result.departments);
    try {
      const outcome = await saveChangedRoots(result.changed, originalsById, (d) => updateAdminDepartment(d.id, toPayload(d)));
      if (outcome.ok) { setNotice("Order saved."); return; }
      const base = outcome.error?.message || "Order could not be saved.";
      const reloaded = await load();
      setError(outcome.compensationFailed
        ? `${base} The order change may have been partly saved.${reloaded ? " The reloaded order is shown." : " Reload the page to confirm the current order."}`
        : reloaded
          ? `${base} The change was undone and the saved order was reloaded.`
          : `${base} The change was undone, but the current order could not be reloaded. Refresh the page before moving sections again.`);
    } finally { setIsMoving(false); }
  };

  const remove = async (d) => {
    const childCount = countDescendants(departments, d.id);
    const childWarning = childCount > 0 ? ` and its ${childCount} subcategor${childCount === 1 ? "y" : "ies"}` : "";
    if (!window.confirm(`Delete section "${d.name}"${childWarning}? Their category pages will be removed.`)) return;
    setError(""); setNotice("");
    try { await deleteAdminDepartment(d.id); setNotice("Department deleted."); await load(); }
    catch (e) {
      if (e.status === 409 && /products.*uncategorized/i.test(e.message || "")) {
        if (window.confirm(`${e.message}\n\nMove all products in this section and its subcategories to Uncategorized and delete the section?`)) {
          try { await deleteAdminDepartment(d.id, { reassignProducts: true }); setNotice("Section and subcategories deleted; products are now uncategorized."); await load(); return; }
          catch (e2) { setError(e2.message || "Department could not be deleted."); return; }
        }
        setError(e.message); return;
      }
      setError(e.message || "Department could not be deleted.");
    }
  };

  const rootDepartments = departments.filter((d) => d.parentId == null);

  return (
    <div className="admin-collections-page">
      <Link className="admin-collections-back" to="/admin"><FiArrowLeft aria-hidden="true" /> Admin overview</Link>
      <header className="admin-collections-heading">
        <div>
          <p className="admin-eyebrow">Catalog organization</p>
          <h1>Product categories</h1>
          <p>Organize products into clear sections. Categories appear in Browse category and can contain smaller sections.</p>
        </div>
        <button className="admin-collections-save" type="button" onClick={() => { setIsAdding(true); setDraft(emptyDepartment()); }}><FiPlus aria-hidden="true" /> New category</button>
      </header>

      {notice && <p className="admin-collections-feedback" role="status">{notice}</p>}
      {error && <p className="admin-collections-error" role="alert">{error}</p>}

      {isAdding && (
        <article className="admin-collection-card admin-department-card admin-department-card--new">
          <div className="admin-department-create">
            <h2>Create a section and its subcategories</h2>
            <p>The section name appears in navigation. Add its subcategories here; each one gets its own product page.</p>
            <label className="admin-collection-name admin-department-field"><span>Section name</span>
              <input value={draft.name} maxLength={128} placeholder="e.g. KEMRA Perfumes" onChange={(e) => setDraft((current) => ({ ...current, name: e.target.value, slug: slugify(e.target.value) }))} />
            </label>
            <label className="admin-collection-name admin-department-field"><span>Section description</span>
              <textarea value={draft.description} maxLength={4000} rows={3} placeholder="A short introduction shown above the section’s product slider" onChange={(e) => setDraft((current) => ({ ...current, description: e.target.value }))} />
            </label>
            <div className="admin-department-children">
              <div><h3>Subcategories</h3><p>Each subcategory has its own page. Products assigned to them appear in this section’s home slider.</p></div>
              {draft.childCategories.map((child, index) => (
                <div className="admin-department-child-row" key={index}>
                  <label className="admin-collection-name"><span>Subcategory {index + 1}</span>
                    <input value={child.name} maxLength={128} placeholder="e.g. Men" onChange={(e) => setDraft((current) => ({ ...current, childCategories: current.childCategories.map((entry, i) => i === index ? { name: e.target.value, slug: slugify(e.target.value) } : entry) }))} />
                  </label>
                  <button type="button" aria-label={`Remove subcategory ${index + 1}`} onClick={() => setDraft((current) => ({ ...current, childCategories: current.childCategories.filter((_, i) => i !== index) }))}>Remove</button>
                </div>
              ))}
              <button className="admin-department-add-child" type="button" onClick={() => setDraft((current) => ({ ...current, childCategories: [...current.childCategories, blankChild()] }))}>+ Add subcategory</button>
            </div>
            <div className="admin-department-actions">
              <button className="admin-department-save" type="button" disabled={savingId === "new" || !draft.name.trim()} onClick={createDepartmentTree}>{savingId === "new" ? "Saving…" : "Create section"}</button>
              <button type="button" onClick={() => setIsAdding(false)}>Cancel</button>
            </div>
          </div>
        </article>
      )}

      {loading ? <p>Loading categories…</p> : null}
      {!loading && departments.length === 0 && !isAdding ? <p>No categories yet. Create one like “Perfumes” or “Makeup”.</p> : null}

      <section className="admin-collections-list admin-departments-list" aria-label="Product categories">
        {rootDepartments.map((d, index) => (
          <article className="admin-collection-card admin-department-card" key={d.id}>
            <DepartmentEditor value={d} editing={editingIds.has(d.id)} onEdit={() => setEditingIds((current) => new Set(current).add(d.id))}
              onChange={(changes) => updateLocal(d.id, changes)} saving={savingId === d.id}
              onSave={() => saveEdit(d)}
              onCancel={() => cancelEdit(d.id)} departments={departments} selfId={d.id} />
            <section className="admin-department-nested" aria-label={`${d.name} subcategories`}>
              <h2>Subcategories</h2>
              {departments.filter((child) => child.parentId === d.id).length === 0 && <p>No subcategories yet.</p>}
              {departments.filter((child) => child.parentId === d.id).map((child) => (
                <div className="admin-department-nested-row" key={child.id}>
                  <DepartmentEditor value={child} editing={editingIds.has(child.id)} onEdit={() => setEditingIds((current) => new Set(current).add(child.id))}
                    onChange={(changes) => updateLocal(child.id, changes)} saving={savingId === child.id}
                    onSave={() => saveEdit(child)} onCancel={() => cancelEdit(child.id)} departments={departments} selfId={child.id} />
                  <button className="admin-department-nested-delete" type="button" onClick={() => remove(child)}>Delete subcategory</button>
                </div>
              ))}
              <div className="admin-department-add-existing">
                <label className="admin-collection-name"><span>New subcategory</span>
                  <input value={newChildNames[d.id] || ""} maxLength={128} placeholder="e.g. Men, Women, Mix" onChange={(event) => setNewChildNames((current) => ({ ...current, [d.id]: event.target.value }))} />
                </label>
                <button className="admin-department-add-child" type="button" disabled={savingId === `child-${d.id}` || !(newChildNames[d.id] || "").trim()} onClick={() => addSubcategory(d)}>
                  {savingId === `child-${d.id}` ? "Adding…" : "+ Add subcategory"}
                </button>
              </div>
            </section>
            <div className="admin-collection-card__order" aria-label={`Order controls for ${d.name}`}>
              <button type="button" aria-label={`Move ${d.name} up`} disabled={index === 0 || isMoving} onClick={() => move(d.id, -1)}><FiArrowUp aria-hidden="true" /></button>
              <button type="button" aria-label={`Move ${d.name} down`} disabled={index === rootDepartments.length - 1 || isMoving} onClick={() => move(d.id, 1)}><FiArrowDown aria-hidden="true" /></button>
              <button type="button" aria-label={`Delete ${d.name}`} onClick={() => remove(d)}><FiTrash2 aria-hidden="true" /></button>
              <button type="button" aria-label={d.isVisible ? `Hide ${d.name}` : `Show ${d.name}`} onClick={() => persist({ ...d, isVisible: !d.isVisible })}>
                {d.isVisible ? <FiEye aria-hidden="true" /> : <FiEyeOff aria-hidden="true" />}
              </button>
            </div>
          </article>
        ))}
      </section>
    </div>
  );
}

function countDescendants(departments, rootId) {
  const included = new Set([String(rootId)]);
  let count = 0;
  let found = true;
  while (found) {
    found = false;
    for (const department of departments) {
      if (department.parentId != null && included.has(String(department.parentId)) && !included.has(String(department.id))) {
        included.add(String(department.id));
        count += 1;
        found = true;
      }
    }
  }
  return count;
}

function DepartmentEditor({ value, editing, onEdit, onChange, saving, onSave, onCancel, departments = [], selfId = null }) {
  const set = (k, v) => onChange({ ...value, [k]: v });
  if (!editing) return (
    <div className="admin-department-readonly">
      <div><span>{value.parentId == null ? "Section" : "Subcategory"}</span><strong>{value.name}</strong></div>
      <div><span>Slug</span><code>{value.slug}</code></div>
      {value.parentId == null && <div className="admin-department-readonly-description"><span>Description</span><p>{value.description || "No description yet."}</p></div>}
      <button type="button" className="admin-department-edit" onClick={onEdit}>Edit details</button>
    </div>
  );
  return (
    <div className="admin-collection-card__settings admin-department-editor">
      <label className="admin-collection-name admin-department-field admin-department-field--name">
        <span>Name</span>
        <input value={value.name} maxLength={128} onChange={(e) => set("name", e.target.value)} onBlur={() => { if (!value.slug) set("slug", slugify(value.name)); }} />
      </label>
      <label className="admin-collection-name admin-department-field admin-department-field--slug">
        <span>Slug</span>
        <input value={value.slug} maxLength={128} onChange={(e) => set("slug", slugify(e.target.value))} />
      </label>
      {value.parentId == null && <label className="admin-collection-name admin-department-field admin-department-field--description"><span>Section description</span>
        <textarea value={value.description || ""} maxLength={4000} rows={3} placeholder="Shown below the section title on the home page" onChange={(e) => set("description", e.target.value)} />
      </label>}
      <label className="admin-collection-name admin-department-field admin-department-field--parent"><span>Parent category</span>
        <select value={value.parentId ?? ""} onChange={(e) => set("parentId", e.target.value ? Number(e.target.value) : null)}>
          <option value="">Top-level category</option>
          {departments.filter((d) => d.id !== selfId && (d.parentId == null)).map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}
        </select>
        <small>Leave empty for a main category. Choose a parent to create a child section.</small>
      </label>
      <label className="admin-collection-name admin-department-field admin-department-field--order"><span>Sort order</span><input type="number" min="0" value={value.position ?? 0} onChange={(e) => set("position", Number(e.target.value) || 0)} /></label>
      <div className="admin-department-options">
        <label className="admin-collection-toggle admin-department-toggle"><input type="checkbox" checked={Boolean(value.isVisible)} onChange={(e) => set("isVisible", e.target.checked)} /><span>Visible in store</span></label>
        <label className="admin-collection-toggle admin-department-toggle"><input type="checkbox" checked={Boolean(value.isComingSoon)} onChange={(e) => set("isComingSoon", e.target.checked)} /><span>Coming soon</span></label>
      </div>
      <div className="admin-department-actions">
        <button className="admin-department-save" type="button" disabled={saving} onClick={onSave}>{saving ? "Saving…" : "Save category"}</button>
        {onCancel && <button className="admin-department-cancel" type="button" onClick={onCancel}>Cancel</button>}
      </div>
    </div>
  );
}

export default AdminDepartmentsPage;
