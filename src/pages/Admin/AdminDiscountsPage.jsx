import { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { FiArrowLeft, FiTag } from "react-icons/fi";
import { listAdminDiscounts, saveAdminDiscount, normalizeDiscountCode } from "./adminDiscounts";
import "./AdminDiscountsPage.css";

const emptyDiscount = {
  code: "",
  type: "percentage",
  value: "",
  minimumSubtotal: "",
  startsAt: "",
  endsAt: "",
  active: true,
  maxUsageCount: "",
};

function AdminDiscountsPage() {
  const [discounts, setDiscounts] = useState([]);
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState("");
  const [form, setForm] = useState(emptyDiscount);
  const [editingId, setEditingId] = useState(null);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    listAdminDiscounts({ signal: controller.signal })
      .then((items) => { if (!controller.signal.aborted) setDiscounts(items); })
      .catch((loadError) => { if (!controller.signal.aborted) setLoadError(loadError.message || "Discounts could not be loaded."); })
      .finally(() => { if (!controller.signal.aborted) setIsLoading(false); });
    return () => controller.abort();
  }, []);

  const updateField = (event) => {
    const { name, value, type, checked } = event.target;
    setForm((current) => ({ ...current, [name]: type === "checkbox" ? checked : value }));
    setError("");
    setNotice("");
  };

  const resetForm = () => {
    setForm(emptyDiscount);
    setEditingId(null);
    setError("");
  };

  const handleSubmit = async (event) => {
    event.preventDefault();
    const code = normalizeDiscountCode(form.code);
    const value = Number(form.value);
    const minimumSubtotal = form.minimumSubtotal === "" ? 0 : Number(form.minimumSubtotal);
    if (!/^[A-Z0-9][A-Z0-9_-]{2,19}$/.test(code)) {
      setError("Use 3–20 letters, numbers, hyphens, or underscores for the code.");
      return;
    }
    if (!Number.isFinite(value) || value <= 0 || (form.type === "percentage" && value > 100)) {
      setError(form.type === "percentage" ? "Enter a percentage from 1 to 100." : "Enter a fixed discount greater than zero.");
      return;
    }
    if (!Number.isFinite(minimumSubtotal) || minimumSubtotal < 0) {
      setError("The minimum order value must be zero or more.");
      return;
    }
    if (form.startsAt && form.endsAt && form.endsAt < form.startsAt) {
      setError("The end date must be on or after the start date.");
      return;
    }
    const maxUsageCount = form.maxUsageCount === "" ? null : Number(form.maxUsageCount);
    if (form.maxUsageCount !== "" && (!Number.isInteger(maxUsageCount) || maxUsageCount < 1)) {
      setError("Maximum uses must be a whole number of at least 1, or leave it empty for unlimited use.");
      return;
    }
    if (discounts.some((discount) => normalizeDiscountCode(discount.code) === code && discount.id !== editingId)) {
      setError("That code already exists. Choose a different code.");
      return;
    }

    const nextDiscount = {
      id: editingId,
      code,
      type: form.type,
      value,
      minimumSubtotal,
      startsAt: form.startsAt,
      endsAt: form.endsAt,
      active: form.active,
      maxUsageCount,
    };
    try {
      const saved = await saveAdminDiscount(nextDiscount, editingId);
      setDiscounts((current) => editingId
        ? current.map((discount) => discount.id === editingId ? saved : discount)
        : [saved, ...current]);
      setNotice(`${code} ${editingId ? "updated" : "created"} on the server.`);
      resetForm();
    } catch (saveError) {
      setError(saveError.message || "The discount could not be saved.");
    }
  };

  const editDiscount = (discount) => {
    setEditingId(discount.id);
    setForm({ ...emptyDiscount, ...discount, value: String(discount.value), minimumSubtotal: discount.minimumSubtotal ? String(discount.minimumSubtotal) : "", maxUsageCount: discount.maxUsageCount == null ? "" : String(discount.maxUsageCount) });
    setError("");
    setNotice("");
    window.scrollTo({ top: 0, behavior: "smooth" });
  };

  const toggleDiscount = async (discount) => {
    try {
      const saved = await saveAdminDiscount({ ...discount, active: !discount.active }, discount.id);
      setDiscounts((current) => current.map((item) => item.id === discount.id ? saved : item));
      setNotice(`${discount.code} ${discount.active ? "paused" : "activated"} on the server.`);
    } catch (saveError) {
      setError(saveError.message || "The discount could not be updated.");
    }
  };

  return (
    <div className="admin-discounts-page">
      <Link className="admin-discounts-back" to="/admin"><FiArrowLeft aria-hidden="true" /> Admin overview</Link>
      <header className="admin-discounts-heading">
        <div>
          <p className="admin-eyebrow">Sales and promotions</p>
          <h1>Discounts</h1>
          <p>Create simple codes customers can use in the cart or at checkout.</p>
        </div>
        <span className="admin-discounts-count"><FiTag aria-hidden="true" /> {discounts.length} codes</span>
      </header>

      <p className="admin-discounts-note">Discount codes are stored on the server and are rechecked against the order subtotal at checkout.</p>
      {loadError && <p className="admin-discounts-error" role="alert">{loadError}</p>}
      {notice && <p className="admin-discounts-feedback" role="status">{notice}</p>}
      {error && <p className="admin-discounts-error" role="alert">{error}</p>}

      <form className="admin-discount-form" onSubmit={handleSubmit}>
        <div className="admin-discount-form__heading">
          <span className="admin-discount-form__icon"><FiTag aria-hidden="true" /></span>
          <div><h2>{editingId ? "Edit discount" : "Create discount code"}</h2><p>Choose how much to take off and when the code can be used.</p></div>
        </div>
        <div className="admin-discount-fields">
          <label className="admin-discount-field">
            <span>Discount code</span>
            <input name="code" value={form.code} onChange={updateField} placeholder="e.g. KEMRA10" maxLength={20} autoComplete="off" required />
          </label>
          <label className="admin-discount-field">
            <span>Discount type</span>
            <select name="type" value={form.type} onChange={updateField}>
              <option value="percentage">Percentage off</option>
              <option value="fixed">Fixed amount off</option>
            </select>
          </label>
          <label className="admin-discount-field">
            <span>{form.type === "percentage" ? "Percentage" : "Amount (store currency)"}</span>
            <input name="value" type="number" min="0.01" max={form.type === "percentage" ? 100 : undefined} step="0.01" value={form.value} onChange={updateField} required />
          </label>
          <label className="admin-discount-field">
            <span>Minimum order value (store currency)</span>
            <input name="minimumSubtotal" type="number" min="0" step="0.01" value={form.minimumSubtotal} onChange={updateField} placeholder="No minimum" />
          </label>
          <label className="admin-discount-field">
            <span>Maximum uses (blank = unlimited)</span>
            <input name="maxUsageCount" type="number" min="1" step="1" inputMode="numeric" value={form.maxUsageCount} onChange={updateField} placeholder="No limit" />
          </label>
          <label className="admin-discount-field">
            <span>Starts on</span>
            <input name="startsAt" type="date" value={form.startsAt} onChange={updateField} />
          </label>
          <label className="admin-discount-field">
            <span>Ends on</span>
            <input name="endsAt" type="date" value={form.endsAt} onChange={updateField} />
          </label>
        </div>
        <label className="admin-discount-active"><input name="active" type="checkbox" checked={form.active} onChange={updateField} /><span>Active and available to customers</span></label>
        <div className="admin-discount-form__actions">
          {editingId && <button className="admin-discount-secondary" type="button" onClick={resetForm}>Cancel edit</button>}
          <button className="admin-discount-submit" type="submit">{editingId ? "Save discount" : "Create discount"}</button>
        </div>
      </form>

      <section className="admin-discount-list" aria-labelledby="admin-discount-list-title">
        <div className="admin-discount-list__heading"><div><p className="admin-eyebrow">Your promotions</p><h2 id="admin-discount-list-title">Discount codes</h2></div></div>
        {isLoading ? <p className="admin-discount-empty" role="status">Loading discount codes…</p> : discounts.length === 0 ? (
          <div className="admin-discount-empty"><FiTag aria-hidden="true" /><strong>No discount codes yet</strong><span>Create a code above, then try it in your cart.</span></div>
        ) : (
          <div className="admin-discount-table-wrap">
            <table className="admin-discount-table">
              <thead><tr><th>Code</th><th>Offer</th><th>Minimum</th><th>Usage</th><th>Validity</th><th>Status</th><th><span className="visually-hidden">Actions</span></th></tr></thead>
              <tbody>{discounts.map((discount) => (
                <tr key={discount.id}>
                  <td><strong className="admin-discount-code">{discount.code}</strong></td>
                  <td>{discount.type === "percentage" ? `${discount.value}% off` : `${Number(discount.value).toFixed(2)} off`}</td>
                  <td>{Number(discount.minimumSubtotal) > 0 ? Number(discount.minimumSubtotal).toFixed(2) : "None"}</td>
                  <td>{discount.usageCount ?? 0} / {discount.maxUsageCount == null ? "Unlimited" : discount.maxUsageCount}</td>
                  <td>{discount.startsAt || discount.endsAt ? `${discount.startsAt || "Now"} – ${discount.endsAt || "No end"}` : "Always"}</td>
                  <td><button className={`admin-discount-status${discount.active ? " is-active" : ""}`} type="button" onClick={() => toggleDiscount(discount)}>{discount.active ? "Active" : "Paused"}</button></td>
                  <td className="admin-discount-actions"><button type="button" onClick={() => editDiscount(discount)}>Edit</button></td>
                </tr>
              ))}</tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}

export default AdminDiscountsPage;
