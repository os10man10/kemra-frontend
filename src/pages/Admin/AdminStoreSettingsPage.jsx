import { useCallback, useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { FiArrowLeft, FiMail, FiSave } from "react-icons/fi";
import { FaFacebookF, FaInstagram, FaTiktok, FaWhatsapp } from "react-icons/fa6";
import { isValidSupportEmail, isWebUrl } from "./adminStoreSettings";
import { setLowStockThreshold } from "./adminCatalog";
import { emptyServerStoreSettings, getServerStoreSettings, saveServerStoreSettings } from "../../services/storeSettings";
import "./AdminStoreSettingsPage.css";

const socialFields = [
  { key: "instagram", label: "Instagram", icon: <FaInstagram aria-hidden="true" /> },
  { key: "facebook", label: "Facebook", icon: <FaFacebookF aria-hidden="true" /> },
  { key: "whatsapp", label: "WhatsApp", icon: <FaWhatsapp aria-hidden="true" /> },
  { key: "tiktok", label: "TikTok", icon: <FaTiktok aria-hidden="true" /> },
];

function AdminStoreSettingsPage() {
  const [settings, setSettings] = useState(emptyServerStoreSettings);
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [loading, setLoading] = useState(true);
  const [isLoaded, setIsLoaded] = useState(false);

  const loadSettings = useCallback(async () => {
    try {
      const saved = await getServerStoreSettings();
      setSettings(saved);
      setLowStockThreshold(saved.lowStockThreshold);
      setIsLoaded(true);
      setError("");
      return true;
    } catch (loadError) {
      setIsLoaded(false);
      setError(loadError.message || "Store settings could not be loaded.");
      return false;
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    let active = true;
    getServerStoreSettings()
      .then((saved) => { if (active) { setSettings(saved); setLowStockThreshold(saved.lowStockThreshold); setIsLoaded(true); } })
      .catch((loadError) => { if (active) { setIsLoaded(false); setError(loadError.message || "Store settings could not be loaded."); } })
      .finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, []);

  const updateSocial = (key, value) => {
    setSettings((current) => ({ ...current, socials: { ...current.socials, [key]: value } }));
    setNotice("");
  };

  const save = async (event) => {
    event.preventDefault();
    setError("");
    if (!isLoaded) {
      setError("Store settings have not loaded yet. Reload them before saving.");
      return;
    }
    if (!isValidSupportEmail(settings.supportEmail)) {
      setError("Enter a valid customer support email address. Support email cannot contain spaces, ?, &, #, /, or a backslash.");
      return;
    }
    if (!Number.isInteger(Number(settings.lowStockThreshold)) || Number(settings.lowStockThreshold) < 1 || Number(settings.lowStockThreshold) > 999) {
      setError("Low stock alert must be a whole number between 1 and 999.");
      return;
    }
    const invalidSocial = socialFields.find(({ key }) => !isWebUrl(settings.socials[key] || ""));
    if (invalidSocial) {
      setError(`${invalidSocial.label} needs a valid http or https link, or leave it empty to hide it.`);
      return;
    }
    let saved;
    try {
      saved = await saveServerStoreSettings(settings);
    } catch (saveError) {
      setError(saveError.message || "Store settings could not be saved.");
      return;
    }
    setSettings(saved);
    setLowStockThreshold(saved.lowStockThreshold);
    setNotice("Store settings saved.");
  };

  const reset = async () => {
    setNotice("");
    setError("");
    try {
      const saved = await getServerStoreSettings();
      setSettings(saved);
      setLowStockThreshold(saved.lowStockThreshold);
      setIsLoaded(true);
    } catch (loadError) {
      setError(loadError.message || "Store settings could not be reloaded.");
    }
  };

  return (
    <div className="admin-store-settings-page">
      <Link className="admin-store-settings-back" to="/admin"><FiArrowLeft aria-hidden="true" /> Admin overview</Link>
      <header className="admin-store-settings-heading">
        <div>
          <p className="admin-eyebrow">Store configuration</p>
          <h1>Store settings</h1>
          <p>Manage how customers reach Kemra and the links shown in your footer.</p>
        </div>
        <button className="admin-store-settings-save" type="submit" form="admin-store-settings-form" disabled={!isLoaded}><FiSave aria-hidden="true" /> Save changes</button>
      </header>

      <p className="admin-store-settings-note">Settings are read from and saved to the Kemra Admin API for the single store. Store-wide persistence requires the existing StoreSettings table in the deployed database. No external services are called.</p>
      {loading && <p className="admin-store-settings-note" role="status">Loading store settings.</p>}
      {notice && <p className="admin-store-settings-feedback" role="status">{notice}</p>}
      {error && <p className="admin-store-settings-error" role="alert">{error}</p>}
      {!isLoaded && !loading && (
        <p className="admin-store-settings-note" role="status">Settings are not loaded yet, so saving is disabled until they load successfully. <button type="button" className="admin-settings-reset" onClick={() => { setLoading(true); setNotice(""); void loadSettings(); }}>Retry loading settings</button></p>
      )}

      <form id="admin-store-settings-form" className="admin-store-settings-form" onSubmit={save}>
        <section className="admin-settings-card" aria-labelledby="admin-inventory-settings-title">
          <div className="admin-settings-card__heading">
            <span aria-hidden="true">#</span>
            <div><h2 id="admin-inventory-settings-title">Inventory alerts</h2><p>Choose when a product or option should be marked as low stock in the admin.</p></div>
          </div>
          <label className="admin-settings-field">
            <span>Low stock threshold (pieces)</span>
            <input
              type="number"
              min="1"
              max="999"
              step="1"
              value={settings.lowStockThreshold}
              onChange={(event) => { setSettings((current) => ({ ...current, lowStockThreshold: event.target.value })); setNotice(""); }}
              required
              disabled={!isLoaded}
            />
          </label>
          <p className="admin-settings-hint">For example, set 4 to flag stock from 1 to 4 pieces. Saved to the store settings API above; the backend must enforce inventory during checkout.</p>
        </section>

        <section className="admin-settings-card" aria-labelledby="admin-contact-settings-title">
          <div className="admin-settings-card__heading">
            <span><FiMail aria-hidden="true" /></span>
            <div><h2 id="admin-contact-settings-title">Customer contact</h2><p>Used by the contact form when a customer sends a message.</p></div>
          </div>
          <label className="admin-settings-field">
            <span>Support email</span>
            <input type="email" value={settings.supportEmail} onChange={(event) => { setSettings((current) => ({ ...current, supportEmail: event.target.value })); setNotice(""); }} required disabled={!isLoaded} />
          </label>
        </section>

        <section className="admin-settings-card" aria-labelledby="admin-social-settings-title">
          <div className="admin-settings-card__heading">
            <span><FaInstagram aria-hidden="true" /></span>
            <div><h2 id="admin-social-settings-title">Social channels</h2><p>These links appear on the contact section and in the footer.</p></div>
          </div>
          <div className="admin-social-settings-grid">
            {socialFields.map((field) => (
              <label className="admin-settings-field" key={field.key}>
                <span>{field.icon}{field.label}</span>
                <input type="url" value={settings.socials[field.key] || ""} onChange={(event) => updateSocial(field.key, event.target.value)} placeholder={`https://${field.key}.com/…`} disabled={!isLoaded} />
              </label>
            ))}
          </div>
          <p className="admin-settings-hint">Leave a social link empty to hide that channel from customers.</p>
        </section>

        <section className="admin-settings-card" aria-labelledby="admin-footer-settings-title">
          <div className="admin-settings-card__heading">
            <span>K</span>
            <div><h2 id="admin-footer-settings-title">Footer brand description</h2><p>A short line about Kemra shown beside the logo.</p></div>
          </div>
          <label className="admin-settings-field">
            <span>Description</span>
            <textarea rows="3" maxLength={220} value={settings.footerDescription} onChange={(event) => { setSettings((current) => ({ ...current, footerDescription: event.target.value })); setNotice(""); }} disabled={!isLoaded} />
          </label>
          <p className="admin-settings-character-count">{settings.footerDescription.length} / 220</p>
        </section>

        <div className="admin-store-settings-bottom-actions">
          <button type="button" className="admin-settings-reset" onClick={reset} disabled={loading}>Reload saved settings</button>
          <button type="submit" className="admin-store-settings-save" disabled={!isLoaded}><FiSave aria-hidden="true" /> Save changes</button>
        </div>
      </form>
    </div>
  );
}

export default AdminStoreSettingsPage;
