import { useCallback, useEffect, useState } from "react";
import { FiSearch, FiTruck } from "react-icons/fi";
import { AdminPreviewWorkspace } from "./AdminPreviewWorkspace";
import {
  createSupplier,
  createSupplierAddress,
  createSupplierContact,
  deleteSupplierAddress,
  deleteSupplierContact,
  disableSupplier,
  enableSupplier,
  getSupplier,
  listSuppliers,
  updateSupplier,
  updateSupplierAddress,
  updateSupplierContact,
} from "../../services/adminSuppliers";
import "./AdminPreviewPages.css";

const emptySupplier = { code: "", legalName: "", displayName: "", taxReference: "", paymentTermsDays: "", paymentTermsText: "" };
const emptyContact = { kind: "Primary", name: "", email: "", phone: "" };
const emptyAddress = { kind: "Billing", addressLine1: "", addressLine2: "", city: "", region: "", postalCode: "", country: "Egypt" };

function toPayload(form) {
  return {
    code: form.code.trim(),
    legalName: form.legalName.trim(),
    displayName: form.displayName.trim() || null,
    taxReference: form.taxReference.trim() || null,
    paymentTermsDays: form.paymentTermsDays === "" ? null : Number(form.paymentTermsDays),
    paymentTermsText: form.paymentTermsText.trim() || null,
  };
}

export default function AdminSuppliersPage() {
  const [items, setItems] = useState([]);
  const [total, setTotal] = useState(0);
  const [totalPages, setTotalPages] = useState(0);
  const [page, setPage] = useState(1);
  const [searchInput, setSearchInput] = useState("");
  const [search, setSearch] = useState("");
  const [activeFilter, setActiveFilter] = useState("");
  const [sort, setSort] = useState("createdAt");
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const [createForm, setCreateForm] = useState(emptySupplier);
  const [selected, setSelected] = useState(null);
  const [selectedEtag, setSelectedEtag] = useState(null);
  const [editForm, setEditForm] = useState(emptySupplier);
  const [contactForm, setContactForm] = useState(emptyContact);
  const [editingContactId, setEditingContactId] = useState(null);
  const [addressForm, setAddressForm] = useState(emptyAddress);
  const [editingAddressId, setEditingAddressId] = useState(null);
  const [busy, setBusy] = useState(false);

  const loadList = useCallback(async (signal) => {
    try {
      const data = await listSuppliers({
        search, sort, page, pageSize: 24,
        active: activeFilter === "" ? undefined : activeFilter === "true",
        signal,
      });
      if (signal?.aborted) return;
      setItems(data.items || []);
      setTotal(data.total || 0);
      setTotalPages(data.totalPages || 0);
      setError("");
    } catch (err) {
      if (!signal?.aborted && err.name !== "AbortError") setError(err.message || "Suppliers could not be loaded.");
    } finally {
      if (!signal?.aborted) setLoading(false);
    }
  }, [activeFilter, page, search, sort]);

  useEffect(() => {
    const controller = new AbortController();
    (async () => { await loadList(controller.signal); })();
    return () => controller.abort();
  }, [loadList]);

  const refreshDetail = useCallback(async (id) => {
    const { supplier, etag } = await getSupplier(id);
    setSelected(supplier);
    setSelectedEtag(etag || supplier?.etag || null);
    setEditForm({
      code: supplier?.code || "", legalName: supplier?.legalName || "",
      displayName: supplier?.displayName || "", taxReference: supplier?.taxReference || "",
      paymentTermsDays: supplier?.paymentTermsDays ?? "", paymentTermsText: supplier?.paymentTermsText || "",
    });
    return supplier;
  }, []);

  async function run(action, successMessage) {
    setBusy(true);
    setError("");
    try {
      const result = await action();
      if (successMessage) setNotice(successMessage);
      return result;
    } catch (err) {
      setError(err.message || "The request could not be completed.");
      return null;
    } finally {
      setBusy(false);
    }
  }

  async function handleCreate(event) {
    event.preventDefault();
    const created = await run(() => createSupplier(toPayload(createForm)), "Supplier created.");
    if (created?.supplier) {
      const warnings = created.supplier.duplicateWarnings || [];
      if (warnings.length) setNotice(`Supplier created. Note: ${warnings.join(" ")}`);
      setCreateForm(emptySupplier);
      await refreshDetail(created.supplier.id);
      await loadList();
    }
  }

  async function handleSave(event) {
    event.preventDefault();
    if (!selected) return;
    const updated = await run(() => updateSupplier(selected.id, toPayload(editForm), selectedEtag), "Supplier updated.");
    if (updated?.supplier) {
      const warnings = updated.supplier.duplicateWarnings || [];
      if (warnings.length) setNotice(`Supplier updated. Note: ${warnings.join(" ")}`);
      setSelected(updated.supplier); setSelectedEtag(updated.etag); await loadList();
    }
  }

  async function handleLifecycle(activate) {
    if (!selected) return;
    const reason = window.prompt(activate ? "Reason for reactivating this supplier:" : "Reason for deactivating this supplier:");
    if (!reason?.trim()) return;
    const updated = activate
      ? await run(() => enableSupplier(selected.id, reason.trim(), selectedEtag), "Supplier reactivated.")
      : await run(() => disableSupplier(selected.id, reason.trim(), selectedEtag), "Supplier deactivated.");
    if (updated?.supplier) { setSelected(updated.supplier); setSelectedEtag(updated.etag); await loadList(); }
  }

  async function handleSaveContact(event) {
    event.preventDefault();
    if (!selected) return;
    const payload = { kind: contactForm.kind || null, name: contactForm.name.trim(), email: contactForm.email.trim() || null, phone: contactForm.phone.trim() || null };
    const result = editingContactId
      ? await run(() => updateSupplierContact(selected.id, editingContactId, payload), "Contact updated.")
      : await run(() => createSupplierContact(selected.id, payload), "Contact added.");
    if (result) { await refreshDetail(selected.id); setContactForm(emptyContact); setEditingContactId(null); }
  }

  async function handleDeleteContact(contact) {
    if (!selected || !window.confirm("Delete this contact?")) return;
    const result = await run(() => deleteSupplierContact(selected.id, contact.id), "Contact deleted.");
    if (result !== null) await refreshDetail(selected.id);
  }

  async function handleSaveAddress(event) {
    event.preventDefault();
    if (!selected) return;
    const payload = {
      ...addressForm,
      addressLine2: addressForm.addressLine2.trim() || null,
      region: addressForm.region.trim() || null,
      postalCode: addressForm.postalCode.trim() || null,
    };
    const result = editingAddressId
      ? await run(() => updateSupplierAddress(selected.id, editingAddressId, payload), "Address updated.")
      : await run(() => createSupplierAddress(selected.id, payload), "Address added.");
    if (result) { await refreshDetail(selected.id); setAddressForm(emptyAddress); setEditingAddressId(null); }
  }

  async function handleDeleteAddress(address) {
    if (!selected || !window.confirm("Delete this address?")) return;
    const result = await run(() => deleteSupplierAddress(selected.id, address.id), "Address deleted.");
    if (result !== null) await refreshDetail(selected.id);
  }

  const supplierFields = (form, setForm) => (
    <>
      <label>Code<input value={form.code} onChange={(e) => setForm({ ...form, code: e.target.value })} required /></label>
      <label>Legal name<input value={form.legalName} onChange={(e) => setForm({ ...form, legalName: e.target.value })} required /></label>
      <label>Display name<input value={form.displayName} onChange={(e) => setForm({ ...form, displayName: e.target.value })} /></label>
      <label>Tax reference<input value={form.taxReference} onChange={(e) => setForm({ ...form, taxReference: e.target.value })} /></label>
      <label>Payment terms (days)<input type="number" min="0" value={form.paymentTermsDays} onChange={(e) => setForm({ ...form, paymentTermsDays: e.target.value })} /></label>
      <label>Payment terms text<input value={form.paymentTermsText} onChange={(e) => setForm({ ...form, paymentTermsText: e.target.value })} /></label>
    </>
  );

  return (
    <AdminPreviewWorkspace
      eyebrow="Procurement"
      title="Suppliers"
      stateLabel="Server-managed supplier records"
      notice="Supplier master data is managed on the server. Purchasing and supplier payments are not available yet."
      description="Supplier profiles, contacts, and addresses backed by the server. Procurement documents will reference these records later."
    >
      {error && <p className="admin-preview-error" role="alert">{error}</p>}
      {notice && <p role="status">{notice}</p>}
      <form
        className="admin-preview-panel"
        onSubmit={(event) => { event.preventDefault(); setLoading(true); setPage(1); setSearch(searchInput.trim()); }}
      >
        <div className="admin-preview-panel__head">
          <h2>Supplier directory</h2>
          <label className="admin-preview-search"><FiSearch aria-hidden="true" /><span className="admin-visually-hidden">Search suppliers</span>
            <input type="search" value={searchInput} onChange={(e) => setSearchInput(e.target.value)} placeholder="Search code, name, or contact" />
          </label>
        </div>
        <label>Status
          <select value={activeFilter} onChange={(e) => { setLoading(true); setActiveFilter(e.target.value); setPage(1); }}>
            <option value="">All suppliers</option><option value="true">Active</option><option value="false">Inactive</option>
          </select>
        </label>
        <label>Sort
          <select value={sort} onChange={(e) => { setLoading(true); setSort(e.target.value); setPage(1); }}>
            <option value="createdAt">Newest first</option><option value="legalName">Legal name</option>
          </select>
        </label>
        <button type="submit">Search</button>
      </form>

      {loading ? <p role="status">Loading suppliers…</p> : (
        <section className="admin-preview-panel">
          {items.length ? (
            <div className="admin-preview-table-wrap"><table className="admin-preview-table">
              <thead><tr><th>Code</th><th>Legal name</th><th>Status</th><th></th></tr></thead>
              <tbody>{items.map((s) => (
                <tr key={s.id}>
                  <td><strong>{s.code}</strong></td><td>{s.legalName}</td><td>{s.isActive ? "Active" : "Inactive"}</td>
                  <td><button type="button" disabled={busy} onClick={() => run(() => refreshDetail(s.id))}>View</button></td>
                </tr>))}
              </tbody></table></div>
          ) : <p className="admin-preview-empty"><FiTruck aria-hidden="true" /> No suppliers found.</p>}
          <p>Showing {items.length} of {total} suppliers</p>
          <div>
            <button type="button" disabled={page <= 1} onClick={() => { setLoading(true); setPage((p) => p - 1); }}>Previous</button>
            <span> Page {page} of {Math.max(totalPages, 1)} </span>
            <button type="button" disabled={page >= totalPages} onClick={() => { setLoading(true); setPage((p) => p + 1); }}>Next</button>
          </div>
        </section>
      )}

      <form className="admin-preview-panel" onSubmit={handleCreate}>
        <h2>Create supplier</h2>
        {supplierFields(createForm, setCreateForm)}
        <button type="submit" disabled={busy}>Create supplier</button>
      </form>

      {selected && (
        <section className="admin-preview-panel">
          <h2>Supplier detail: {selected.legalName}</h2>
          <p>Status: {selected.isActive ? "Active" : "Inactive"}</p>
          <form onSubmit={handleSave}>
            {supplierFields(editForm, setEditForm)}
            <button type="submit" disabled={busy}>Save supplier</button>
          </form>
          {selected.isActive
            ? <button type="button" disabled={busy} onClick={() => handleLifecycle(false)}>Deactivate supplier</button>
            : <button type="button" disabled={busy} onClick={() => handleLifecycle(true)}>Reactivate supplier</button>}

          <h3>Contacts</h3>
          {selected.contacts.length ? <ul>{selected.contacts.map((c) => (
            <li key={c.id}>
              <strong>{c.name}</strong>{c.kind ? ` (${c.kind})` : ""} — {c.email || "—"} · {c.phone || "—"}
              <button type="button" disabled={busy} onClick={() => { setEditingContactId(c.id); setContactForm({ kind: c.kind || "Primary", name: c.name, email: c.email || "", phone: c.phone || "" }); }}>Edit</button>
              <button type="button" disabled={busy} onClick={() => handleDeleteContact(c)}>Delete</button>
            </li>))}</ul> : <p>No contacts yet.</p>}
          <form onSubmit={handleSaveContact}>
            <label>Kind
              <select value={contactForm.kind} onChange={(e) => setContactForm({ ...contactForm, kind: e.target.value })}>
                <option>Primary</option><option>Finance</option><option>Operations</option>
              </select>
            </label>
            <label>Name<input value={contactForm.name} onChange={(e) => setContactForm({ ...contactForm, name: e.target.value })} required /></label>
            <label>Email<input type="email" value={contactForm.email} onChange={(e) => setContactForm({ ...contactForm, email: e.target.value })} /></label>
            <label>Phone<input value={contactForm.phone} onChange={(e) => setContactForm({ ...contactForm, phone: e.target.value })} /></label>
            <button type="submit" disabled={busy}>{editingContactId ? "Save contact" : "Add contact"}</button>
            {editingContactId && <button type="button" onClick={() => { setEditingContactId(null); setContactForm(emptyContact); }}>Cancel edit</button>}
          </form>

          <h3>Addresses</h3>
          {selected.addresses.length ? <ul>{selected.addresses.map((a) => (
            <li key={a.id}>
              <strong>{a.kind}</strong>: {a.addressLine1}{a.addressLine2 ? `, ${a.addressLine2}` : ""}, {a.city}{a.region ? `, ${a.region}` : ""}, {a.country}
              <button type="button" disabled={busy} onClick={() => { setEditingAddressId(a.id); setAddressForm({ kind: a.kind, addressLine1: a.addressLine1, addressLine2: a.addressLine2 || "", city: a.city, region: a.region || "", postalCode: a.postalCode || "", country: a.country }); }}>Edit</button>
              <button type="button" disabled={busy} onClick={() => handleDeleteAddress(a)}>Delete</button>
            </li>))}</ul> : <p>No addresses yet.</p>}
          <form onSubmit={handleSaveAddress}>
            <label>Kind
              <select value={addressForm.kind} onChange={(e) => setAddressForm({ ...addressForm, kind: e.target.value })}>
                <option>Billing</option><option>Shipping</option><option>Registered</option>
              </select>
            </label>
            <label>Address line 1<input value={addressForm.addressLine1} onChange={(e) => setAddressForm({ ...addressForm, addressLine1: e.target.value })} required /></label>
            <label>Address line 2<input value={addressForm.addressLine2} onChange={(e) => setAddressForm({ ...addressForm, addressLine2: e.target.value })} /></label>
            <label>City<input value={addressForm.city} onChange={(e) => setAddressForm({ ...addressForm, city: e.target.value })} required /></label>
            <label>Region<input value={addressForm.region} onChange={(e) => setAddressForm({ ...addressForm, region: e.target.value })} /></label>
            <label>Postal code<input value={addressForm.postalCode} onChange={(e) => setAddressForm({ ...addressForm, postalCode: e.target.value })} /></label>
            <label>Country<input value={addressForm.country} onChange={(e) => setAddressForm({ ...addressForm, country: e.target.value })} required /></label>
            <button type="submit" disabled={busy}>{editingAddressId ? "Save address" : "Add address"}</button>
            {editingAddressId && <button type="button" onClick={() => { setEditingAddressId(null); setAddressForm(emptyAddress); }}>Cancel edit</button>}
          </form>
        </section>
      )}
    </AdminPreviewWorkspace>
  );
}
