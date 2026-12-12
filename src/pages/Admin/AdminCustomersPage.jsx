import { useCallback, useEffect, useRef, useState } from "react";
import { FiSearch, FiUsers } from "react-icons/fi";
import { AdminPreviewWorkspace } from "./AdminPreviewWorkspace";
import {
  completeContactChallenge,
  createCustomer,
  createCustomerAddress,
  createCustomerContact,
  deleteCustomerAddress,
  disableCustomer,
  enableCustomer,
  getCustomer,
  issueContactChallenge,
  listCustomerLinkSuggestions,
  listCustomerOrders,
  listCustomers,
  revokeCustomerContact,
  updateCustomer,
  updateCustomerAddress,
  updateCustomerContact,
} from "../../services/adminCustomers";
import { formatMoney } from "../../money";
import "./AdminPreviewPages.css";

// C-04: a successful save may reset a form only when the current values are
// still exactly the submitted snapshot; newer in-flight edits are preserved.
function sameFormValues(current, submitted) {
  return JSON.stringify(current) === JSON.stringify(submitted);
}

const emptyAddress = { kind: "Shipping", addressLine1: "", addressLine2: "", city: "", region: "", postalCode: "", country: "Egypt", isDefault: false };
const emptyContact = { channel: "Email", label: "", displayValue: "", isPrimary: false };

export default function AdminCustomersPage() {
  const [items, setItems] = useState([]);
  const [total, setTotal] = useState(0);
  const [totalPages, setTotalPages] = useState(0);
  const [page, setPage] = useState(1);
  const [searchInput, setSearchInput] = useState("");
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState("");
  const [sort, setSort] = useState("createdAt");
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const [createName, setCreateName] = useState("");
  const [createEmail, setCreateEmail] = useState("");
  const [createPhone, setCreatePhone] = useState("");

  const [selected, setSelected] = useState(null);
  const [selectedEtag, setSelectedEtag] = useState(null);
  const [detailName, setDetailName] = useState("");
  const [orders, setOrders] = useState([]);
  const [suggestions, setSuggestions] = useState([]);
  const [contactForm, setContactForm] = useState(emptyContact);
  const [editingContactId, setEditingContactId] = useState(null);
  const [addressForm, setAddressForm] = useState(emptyAddress);
  const [editingAddressId, setEditingAddressId] = useState(null);
  const [issued, setIssued] = useState(null);
  const [completeCode, setCompleteCode] = useState("");
  const [busy, setBusy] = useState(false);
  const contactFormRef = useRef(contactForm);
  const addressFormRef = useRef(addressForm);
  useEffect(() => { contactFormRef.current = contactForm; }, [contactForm]);
  useEffect(() => { addressFormRef.current = addressForm; }, [addressForm]);

  const loadList = useCallback(async (signal) => {
    try {
      const data = await listCustomers({ search, status: status || undefined, sort, page, pageSize: 24, signal });
      if (signal?.aborted) return;
      setItems(data.items || []);
      setTotal(data.total || 0);
      setTotalPages(data.totalPages || 0);
      setError("");
    } catch (err) {
      if (!signal?.aborted && err.name !== "AbortError") setError(err.message || "Customers could not be loaded.");
    } finally {
      if (!signal?.aborted) setLoading(false);
    }
  }, [page, search, sort, status]);

  useEffect(() => {
    const controller = new AbortController();
    (async () => { await loadList(controller.signal); })();
    return () => controller.abort();
  }, [loadList]);

  const refreshDetail = useCallback(async (id) => {
    const { customer, etag } = await getCustomer(id);
    setSelected(customer);
    setSelectedEtag(etag || customer?.etag || null);
    setDetailName(customer?.displayName || "");
    const [orderData, suggestionData] = await Promise.all([
      listCustomerOrders(id, { page: 1, pageSize: 24 }),
      listCustomerLinkSuggestions(id),
    ]);
    setOrders(orderData.items || []);
    setSuggestions(suggestionData);
    return customer;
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
    const contacts = [];
    if (createEmail.trim()) contacts.push({ channel: "Email", label: "", displayValue: createEmail.trim(), isPrimary: true });
    if (createPhone.trim()) contacts.push({ channel: "Phone", label: "", displayValue: createPhone.trim(), isPrimary: contacts.length === 0 });
    const created = await run(() => createCustomer({ displayName: createName.trim(), contacts }), "Customer created.");
    if (created?.customer) {
      setCreateName(""); setCreateEmail(""); setCreatePhone("");
      const warnings = created.customer.duplicateWarnings || [];
      if (warnings.length) setNotice(`Customer created. Note: ${warnings.join(" ")}`);
      await refreshDetail(created.customer.id);
      await loadList();
    }
  }

  async function handleSelect(id) {
    await run(async () => { await refreshDetail(id); return true; }, "");
  }

  async function handleSaveName(event) {
    event.preventDefault();
    if (!selected) return;
    const updated = await run(() => updateCustomer(selected.id, { displayName: detailName.trim() }, selectedEtag), "Customer updated.");
    if (updated?.customer) { setSelected(updated.customer); setSelectedEtag(updated.etag); await loadList(); }
  }

  async function handleLifecycle(disable) {
    if (!selected) return;
    const reason = window.prompt(disable ? "Reason for disabling this customer:" : "Reason for enabling this customer:");
    if (!reason?.trim()) return;
    const updated = disable
      ? await run(() => disableCustomer(selected.id, reason.trim(), selectedEtag), "Customer disabled.")
      : await run(() => enableCustomer(selected.id, reason.trim(), selectedEtag), "Customer enabled.");
    if (updated?.customer) { setSelected(updated.customer); setSelectedEtag(updated.etag); await loadList(); }
  }

  async function handleSaveContact(event) {
    event.preventDefault();
    if (!selected) return;
    const submittedContact = { ...contactForm };
    const resetIfUnchanged = () => {
      if (sameFormValues(contactFormRef.current, submittedContact)) {
        setContactForm(emptyContact);
        setEditingContactId(null);
      }
    };
    if (editingContactId) {
      const contact = selected.contacts.find((c) => c.id === editingContactId);
      const result = await run(() => updateCustomerContact(selected.id, editingContactId, submittedContact, contact?.etag), "Contact updated.");
      if (result) {
        resetIfUnchanged();
        await refreshDetail(selected.id);
      }
    } else {
      const result = await run(() => createCustomerContact(selected.id, submittedContact), "Contact added.");
      if (result) {
        const warnings = result.contact?.duplicateWarnings || [];
        if (warnings.length) setNotice(`Contact added. Note: ${warnings.join(" ")}`);
        resetIfUnchanged();
        await refreshDetail(selected.id);
      }
    }
  }

  async function handleRevokeContact(contact) {
    if (!selected) return;
    const reason = window.prompt("Reason for revoking this contact:");
    if (!reason?.trim()) return;
    const result = await run(() => revokeCustomerContact(selected.id, contact.id, reason.trim(), contact.etag), "Contact revoked.");
    if (result) await refreshDetail(selected.id);
  }

  async function handleIssueChallenge(contact) {
    if (!selected) return;
    const reason = window.prompt("Reason for issuing a verification code:");
    if (!reason?.trim()) return;
    const result = await run(() => issueContactChallenge(selected.id, contact.id, reason.trim()), null);
    if (result?.code) {
      setIssued({ ...result, contactId: contact.id });
      setNotice("Verification code issued. Relay it to the customer through their original contact channel; a different admin must complete the verification.");
    }
  }

  async function handleCompleteChallenge(event) {
    event.preventDefault();
    if (!selected || !issued) return;
    const result = await run(
      () => completeContactChallenge(selected.id, issued.contactId, { challengeId: issued.challengeId, code: completeCode.trim() }),
      "Contact verified.",
    );
    if (result) {
      setIssued(null);
      setCompleteCode("");
      await refreshDetail(selected.id);
    }
  }

  async function handleSaveAddress(event) {
    event.preventDefault();
    if (!selected) return;
    const submittedAddress = { ...addressForm };
    const resetIfUnchanged = () => {
      if (sameFormValues(addressFormRef.current, submittedAddress)) {
        setAddressForm(emptyAddress);
        setEditingAddressId(null);
      }
    };
    if (editingAddressId) {
      const address = selected.addresses.find((a) => a.id === editingAddressId);
      const result = await run(() => updateCustomerAddress(selected.id, editingAddressId, submittedAddress, address?.etag), "Address updated.");
      if (result) {
        resetIfUnchanged();
        await refreshDetail(selected.id);
      }
    } else {
      const result = await run(() => createCustomerAddress(selected.id, submittedAddress), "Address added.");
      if (result) {
        resetIfUnchanged();
        await refreshDetail(selected.id);
      }
    }
  }

  async function handleDeleteAddress(address) {
    if (!selected || !window.confirm("Delete this address?")) return;
    const result = await run(() => deleteCustomerAddress(selected.id, address.id, address.etag), "Address deleted.");
    if (result !== null) await refreshDetail(selected.id);
  }

  return (
    <AdminPreviewWorkspace
      eyebrow="Sales"
      title="Customers"
      stateLabel="Server-managed customer records"
      notice="Customer master data is managed on the server. Guest checkout remains available without an account; guest-order linking is not available yet."
      description="Customer profiles, contacts, addresses, and linked-order history backed by the server. Contact changes never rewrite historical order snapshots."
    >
      {error && <p className="admin-preview-error" role="alert">{error}</p>}
      {notice && <p role="status">{notice}</p>}
      <form
        className="admin-preview-panel"
        onSubmit={(event) => { event.preventDefault(); setLoading(true); setPage(1); setSearch(searchInput.trim()); }}
      >
        <div className="admin-preview-panel__head">
          <h2 id="admin-customers-title">Customer directory</h2>
          <label className="admin-preview-search"><FiSearch aria-hidden="true" /><span className="admin-visually-hidden">Search customers</span>
            <input type="search" value={searchInput} onChange={(e) => setSearchInput(e.target.value)} placeholder="Search name, email, or phone" />
          </label>
        </div>
        <label>Status
          <select value={status} onChange={(e) => { setLoading(true); setStatus(e.target.value); setPage(1); }}>
            <option value="">All statuses</option><option value="Active">Active</option><option value="Disabled">Disabled</option>
          </select>
        </label>
        <label>Sort
          <select value={sort} onChange={(e) => { setLoading(true); setSort(e.target.value); setPage(1); }}>
            <option value="createdAt">Newest first</option><option value="name">Name</option>
          </select>
        </label>
        <button type="submit">Search</button>
      </form>

      {loading ? <p role="status">Loading customers…</p> : (
        <section className="admin-preview-panel">
          {items.length ? (
            <div className="admin-preview-table-wrap"><table className="admin-preview-table">
              <thead><tr><th>Customer</th><th>Email</th><th>Phone</th><th>Status</th><th></th></tr></thead>
              <tbody>{items.map((c) => (
                <tr key={c.id}>
                  <td><strong>{c.displayName}</strong></td><td>{c.primaryEmail || "—"}</td><td>{c.primaryPhone || "—"}</td><td>{c.status}</td>
                  <td><button type="button" disabled={busy} onClick={() => handleSelect(c.id)}>View</button></td>
                </tr>))}
              </tbody></table></div>
          ) : <p className="admin-preview-empty"><FiUsers aria-hidden="true" /> No customers found.</p>}
          <p>Showing {items.length} of {total} customers</p>
          <div>
            <button type="button" disabled={page <= 1} onClick={() => { setLoading(true); setPage((p) => p - 1); }}>Previous</button>
            <span> Page {page} of {Math.max(totalPages, 1)} </span>
            <button type="button" disabled={page >= totalPages} onClick={() => { setLoading(true); setPage((p) => p + 1); }}>Next</button>
          </div>
        </section>
      )}

      <form className="admin-preview-panel" onSubmit={handleCreate}>
        <h2>Create customer</h2>
        <label>Display name<input value={createName} onChange={(e) => setCreateName(e.target.value)} required /></label>
        <label>Email<input type="email" value={createEmail} onChange={(e) => setCreateEmail(e.target.value)} placeholder="Optional if phone is given" /></label>
        <label>Phone<input value={createPhone} onChange={(e) => setCreatePhone(e.target.value)} placeholder="Optional if email is given" /></label>
        <button type="submit" disabled={busy}>Create customer</button>
      </form>

      {selected && (
        <section className="admin-preview-panel">
          <h2>Customer detail: {selected.displayName}</h2>
          <p>Status: {selected.status}</p>
          <form onSubmit={handleSaveName}>
            <label>Display name<input value={detailName} onChange={(e) => setDetailName(e.target.value)} required /></label>
            <button type="submit" disabled={busy}>Save name</button>
          </form>
          {selected.status === "Active"
            ? <button type="button" disabled={busy} onClick={() => handleLifecycle(true)}>Disable customer</button>
            : <button type="button" disabled={busy} onClick={() => handleLifecycle(false)}>Enable customer</button>}

          <h3>Contacts</h3>
          {selected.contacts.length ? <ul>{selected.contacts.map((c) => (
            <li key={c.id}>
              <strong>{c.channel}</strong> {c.displayValue} {c.label ? `(${c.label})` : ""} — {c.verificationStatus}{c.isPrimary ? " · primary" : ""} · {c.status}
              {c.status === "Active" && <>
                <button type="button" disabled={busy} onClick={() => { setEditingContactId(c.id); setContactForm({ channel: c.channel, label: c.label || "", displayValue: c.displayValue, isPrimary: c.isPrimary }); }}>Edit</button>
                <button type="button" disabled={busy} onClick={() => handleRevokeContact(c)}>Revoke</button>
                {c.verificationStatus !== "Verified" && <button type="button" disabled={busy} onClick={() => handleIssueChallenge(c)}>Verify</button>}
              </>}
            </li>))}</ul> : <p>No contacts yet.</p>}
          <form onSubmit={handleSaveContact}>
            <label>Channel
              <select value={contactForm.channel} onChange={(e) => setContactForm({ ...contactForm, channel: e.target.value })}>
                <option>Email</option><option>Phone</option>
              </select>
            </label>
            <label>Label<input value={contactForm.label} onChange={(e) => setContactForm({ ...contactForm, label: e.target.value })} /></label>
            <label>Value<input value={contactForm.displayValue} onChange={(e) => setContactForm({ ...contactForm, displayValue: e.target.value })} required /></label>
            <label><input type="checkbox" checked={contactForm.isPrimary} onChange={(e) => setContactForm({ ...contactForm, isPrimary: e.target.checked })} /> Primary for this channel</label>
            <button type="submit" disabled={busy}>{editingContactId ? "Save contact" : "Add contact"}</button>
            {editingContactId && <button type="button" onClick={() => { setEditingContactId(null); setContactForm(emptyContact); }}>Cancel edit</button>}
          </form>
          {issued && (
            <div>
              <p role="status">Verification code for the selected contact: <strong>{issued.code}</strong> — relay it to the customer through their original contact channel. A different admin must complete this verification; the code is shown only once.</p>
              <form onSubmit={handleCompleteChallenge}>
                <label>Verification code<input value={completeCode} onChange={(e) => setCompleteCode(e.target.value)} required inputMode="numeric" /></label>
                <button type="submit" disabled={busy}>Complete verification</button>
              </form>
            </div>
          )}

          <h3>Addresses</h3>
          {selected.addresses.length ? <ul>{selected.addresses.map((a) => (
            <li key={a.id}>
              <strong>{a.kind}</strong>{a.isDefault ? " · default" : ""}: {a.addressLine1}{a.addressLine2 ? `, ${a.addressLine2}` : ""}, {a.city}{a.region ? `, ${a.region}` : ""}, {a.country}
              <button type="button" disabled={busy} onClick={() => { setEditingAddressId(a.id); setAddressForm({ kind: a.kind, addressLine1: a.addressLine1, addressLine2: a.addressLine2 || "", city: a.city, region: a.region || "", postalCode: a.postalCode || "", country: a.country, isDefault: a.isDefault }); }}>Edit</button>
              <button type="button" disabled={busy} onClick={() => handleDeleteAddress(a)}>Delete</button>
            </li>))}</ul> : <p>No addresses yet.</p>}
          <form onSubmit={handleSaveAddress}>
            <label>Kind
              <select value={addressForm.kind} onChange={(e) => setAddressForm({ ...addressForm, kind: e.target.value })}>
                <option>Shipping</option><option>Billing</option>
              </select>
            </label>
            <label>Address line 1<input value={addressForm.addressLine1} onChange={(e) => setAddressForm({ ...addressForm, addressLine1: e.target.value })} required /></label>
            <label>Address line 2<input value={addressForm.addressLine2} onChange={(e) => setAddressForm({ ...addressForm, addressLine2: e.target.value })} /></label>
            <label>City<input value={addressForm.city} onChange={(e) => setAddressForm({ ...addressForm, city: e.target.value })} required /></label>
            <label>Region<input value={addressForm.region} onChange={(e) => setAddressForm({ ...addressForm, region: e.target.value })} /></label>
            <label>Postal code<input value={addressForm.postalCode} onChange={(e) => setAddressForm({ ...addressForm, postalCode: e.target.value })} /></label>
            <label>Country<input value={addressForm.country} onChange={(e) => setAddressForm({ ...addressForm, country: e.target.value })} required /></label>
            <label><input type="checkbox" checked={addressForm.isDefault} onChange={(e) => setAddressForm({ ...addressForm, isDefault: e.target.checked })} /> Default for this kind</label>
            <button type="submit" disabled={busy}>{editingAddressId ? "Save address" : "Add address"}</button>
            {editingAddressId && <button type="button" onClick={() => { setEditingAddressId(null); setAddressForm(emptyAddress); }}>Cancel edit</button>}
          </form>

          <h3>Linked orders</h3>
          {orders.length ? <ul>{orders.map((o) => <li key={o.id}>{o.orderNumber} — {o.orderStatus} / {o.paymentStatus} / {o.fulfillmentStatus} — {formatMoney(o.totalAmount, o.currencyCode)}</li>)}</ul> : <p>No linked orders yet. Guest-order linking is not available yet.</p>}

          <h3>Possible guest-order matches (read-only hints)</h3>
          <p>These unlinked orders share a contact value with this customer. A match is not proof of ownership or consent and never links automatically.</p>
          {suggestions.length ? <ul>{suggestions.map((s) => <li key={s.orderId}>{s.orderNumber} — matched by {s.matchedChannel}: {s.maskedSnapshotContact}</li>)}</ul> : <p>No suggestions.</p>}
        </section>
      )}
    </AdminPreviewWorkspace>
  );
}
