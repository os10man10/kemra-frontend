import { useCallback, useEffect, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { FiArrowDown, FiArrowLeft, FiArrowUp, FiEye, FiEyeOff, FiPlus, FiSave, FiTrash2, FiUpload, FiX } from "react-icons/fi";
import { createAdminBanner, deleteAdminBanner, listAdminBanners, listBannerDestinations, resolveBannerMediaUrl, updateAdminBanner } from "../../services/adminBanners";
import { listAdminMedia, uploadAdminMedia } from "../../services/adminMedia";
import { isValidBannerLink } from "./adminBanners";
import "./AdminBannersPage.css";

async function prepareBannerImage(file) {
  if (!file?.type.startsWith("image/")) throw new Error("Choose an image file.");
  if (file.size > 12 * 1024 * 1024) throw new Error("Choose an image smaller than 12 MB.");

  const source = await new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result);
    reader.onerror = () => reject(new Error("The image could not be read."));
    reader.readAsDataURL(file);
  });
  const image = await new Promise((resolve, reject) => {
    const element = new Image();
    element.onload = () => resolve(element);
    element.onerror = () => reject(new Error("The selected image is invalid."));
    element.src = source;
  });

  const scale = Math.min(1, 2000 / Math.max(image.naturalWidth, image.naturalHeight));
  const canvas = document.createElement("canvas");
  canvas.width = Math.max(1, Math.round(image.naturalWidth * scale));
  canvas.height = Math.max(1, Math.round(image.naturalHeight * scale));
  canvas.getContext("2d").drawImage(image, 0, 0, canvas.width, canvas.height);

  for (const quality of [0.82, 0.72, 0.62, 0.52]) {
    const compressed = await new Promise((resolve) => canvas.toBlob(resolve, "image/webp", quality));
    if (compressed && compressed.size <= 450 * 1024) return compressed;
  }
  throw new Error("This image is still too large after compression. Choose a smaller image.");
}

function makeNewBanner() {
  return {
    tempId: `new-${globalThis.crypto?.randomUUID?.() || Date.now()}`,
    id: null,
    eyebrow: "KEMRA COLLECTION",
    title: "NEW\nCOLLECTION",
    description: "A NEW CHAPTER\nIN THE KEMRA STORY",
    buttonLabel: "Shop Now",
    ctaLink: "/",
    destinationKind: "link",
    categoryId: null,
    collectionId: null,
    alt: "",
    enabled: false,
    showEyebrow: true,
    showTitle: true,
    showDescription: true,
    showButton: true,
    contentAlignment: "left",
    overlayOpacity: 48,
    startsAt: null,
    endsAt: null,
    mediaAssetId: null,
    mediaUrl: "",
    mediaKind: "Image",
    posterMediaAssetId: null,
    posterUrl: "",
  };
}

function fromApiBanner(dto) {
  return {
    tempId: `banner-${dto.id}`,
    id: dto.id,
    eyebrow: dto.eyebrow || "",
    title: dto.title || "",
    description: dto.subtitle || "",
    buttonLabel: dto.ctaLabel || "",
    ctaLink: dto.ctaLink || "",
    destinationKind: dto.categoryId ? "category" : dto.collectionId ? "collection" : dto.ctaLink ? "link" : "none",
    categoryId: dto.categoryId ?? null,
    collectionId: dto.collectionId ?? null,
    alt: dto.altText || "",
    enabled: Boolean(dto.isVisible),
    showEyebrow: dto.showEyebrow !== false,
    showTitle: dto.showTitle !== false,
    showDescription: dto.showDescription !== false,
    showButton: dto.showButton !== false,
    contentAlignment: dto.contentAlignment || "left",
    overlayOpacity: dto.overlayOpacity ?? 48,
    startsAt: dto.startsAt || null,
    endsAt: dto.endsAt || null,
    mediaAssetId: dto.mediaAssetId,
    mediaUrl: resolveBannerMediaUrl(dto.mediaUrl) || "",
    mediaKind: dto.mediaKind || "Image",
    posterMediaAssetId: dto.posterMediaAssetId ?? null,
    posterUrl: resolveBannerMediaUrl(dto.posterUrl) || "",
  };
}

function textOrNull(value) {
  const trimmed = String(value ?? "").trim();
  return trimmed ? trimmed : null;
}

function toLocalInput(iso) {
  if (!iso) return "";
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return "";
  const pad = (n) => String(n).padStart(2, "0");
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

function toPayload(banner, position) {
  return {
    eyebrow: textOrNull(banner.eyebrow),
    title: textOrNull(banner.title),
    subtitle: textOrNull(banner.description),
    ctaLabel: textOrNull(banner.buttonLabel),
    ctaLink: banner.destinationKind === "link" ? textOrNull(banner.ctaLink) : null,
    altText: textOrNull(banner.alt),
    mediaAssetId: banner.mediaAssetId,
    posterMediaAssetId: banner.mediaKind === "Video" ? banner.posterMediaAssetId : null,
    categoryId: banner.destinationKind === "category" ? banner.categoryId : null,
    collectionId: banner.destinationKind === "collection" ? banner.collectionId : null,
    position,
    isVisible: Boolean(banner.enabled),
    showEyebrow: Boolean(banner.showEyebrow),
    showTitle: Boolean(banner.showTitle),
    showDescription: Boolean(banner.showDescription),
    showButton: Boolean(banner.showButton),
    contentAlignment: banner.contentAlignment || "left",
    overlayOpacity: Number(banner.overlayOpacity ?? 48),
    startsAt: banner.startsAt ? new Date(banner.startsAt).toISOString() : null,
    endsAt: banner.endsAt ? new Date(banner.endsAt).toISOString() : null,
  };
}

function AdminBannersPage() {
  const [banners, setBanners] = useState([]);
  const [deletedIds, setDeletedIds] = useState([]);
  const [categories, setCategories] = useState([]);
  const [collections, setCollections] = useState([]);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [busyBanner, setBusyBanner] = useState("");
  const [picker, setPicker] = useState(null);
  const [pickerItems, setPickerItems] = useState([]);
  const [pickerLoading, setPickerLoading] = useState(false);
  const previewUrlsRef = useRef([]);

  const load = useCallback(async () => {
    setLoading(true);
    setError("");
    try {
      const [list, destinations] = await Promise.all([
        listAdminBanners({ pageSize: 100 }),
        listBannerDestinations().catch(() => ({ categories: [], collections: [] })),
      ]);
      setBanners((list.items || []).map(fromApiBanner));
      setCategories(destinations.categories || []);
      setCollections(destinations.collections || []);
      setDeletedIds([]);
    } catch (loadError) {
      setError(loadError.message || "Banners could not be loaded.");
      setBanners([]);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => { load(); }, [load]);
  useEffect(() => () => previewUrlsRef.current.forEach((url) => URL.revokeObjectURL(url)), []);

  const updateBanner = (tempId, changes) => {
    setBanners((current) => current.map((banner) => banner.tempId === tempId ? { ...banner, ...changes } : banner));
    setNotice("");
  };

  const addBanner = () => {
    setBanners((current) => [...current, makeNewBanner()]);
    setNotice("");
    setError("");
  };

  const removeBanner = (banner) => {
    if (banner.id) setDeletedIds((current) => [...current, banner.id]);
    setBanners((current) => current.filter((item) => item.tempId !== banner.tempId));
    setNotice("");
  };

  const moveBanner = (index, direction) => {
    const target = index + direction;
    if (target < 0 || target >= banners.length) return;
    setBanners((current) => {
      const reordered = [...current];
      [reordered[index], reordered[target]] = [reordered[target], reordered[index]];
      return reordered;
    });
    setNotice("");
  };

  const applyAsset = (banner, asset, purpose) => {
    if (purpose === "poster") {
      updateBanner(banner.tempId, { posterMediaAssetId: asset.id, posterUrl: resolveBannerMediaUrl(asset.url) || asset.url });
      return;
    }
    updateBanner(banner.tempId, {
      mediaAssetId: asset.id,
      mediaUrl: resolveBannerMediaUrl(asset.url) || asset.url,
      mediaKind: asset.kind || "Image",
      ...(asset.kind === "Image" ? { posterMediaAssetId: null, posterUrl: "" } : {}),
    });
  };

  const handleUpload = async (banner, file, purpose) => {
    if (!file) return;
    setBusyBanner(banner.tempId);
    setError("");
    try {
      let asset;
      if (purpose === "poster" || file.type.startsWith("image/")) {
        const prepared = await prepareBannerImage(file);
        asset = await uploadAdminMedia(prepared);
        if (purpose === "primary" && asset.kind === "Video") throw new Error("Choose an image for an image banner, or pick a video from the media library.");
      } else if (file.type.startsWith("video/")) {
        if (purpose === "poster") throw new Error("A poster must be an image.");
        if (file.size > 50 * 1024 * 1024) throw new Error("Choose a video smaller than 50 MB.");
        asset = await uploadAdminMedia(file);
      } else {
        throw new Error("Choose an image or video file.");
      }
      applyAsset(banner, asset, purpose);
    } catch (uploadError) {
      setError(uploadError.message || "The selected media could not be uploaded.");
    } finally {
      setBusyBanner("");
    }
  };

  const openPicker = async (banner, purpose) => {
    setPicker({ tempId: banner.tempId, purpose });
    setPickerLoading(true);
    setError("");
    try {
      const data = await listAdminMedia({ kind: purpose === "poster" ? "Image" : "All", pageSize: 24 });
      setPickerItems(data.items || []);
    } catch (pickerError) {
      setError(pickerError.message || "Media library could not be loaded.");
      setPickerItems([]);
    } finally {
      setPickerLoading(false);
    }
  };

  const save = async () => {
    setError("");
    setNotice("");
    if (banners.some((banner) => !banner.eyebrow.trim() || !banner.title.trim())) {
      setError("Complete the brand name and headline for each banner.");
      return;
    }
    if (banners.some((banner) => banner.destinationKind === "link" && banner.ctaLink.trim() && !isValidBannerLink(banner.ctaLink))) {
      setError("Destination links must be internal paths starting with / and must not start with //.");
      return;
    }
    if (banners.some((banner) => banner.enabled && !banner.mediaAssetId)) {
      setError("Add an image or video before showing a banner on the storefront.");
      return;
    }
    if (banners.some((banner) => !banner.mediaAssetId)) {
      setError("Every banner needs a primary image or video. Pick or upload media for each banner.");
      return;
    }
    setSaving(true);
    const totalOps = deletedIds.length + banners.length;
    let completedOps = 0;
    try {
      for (const id of deletedIds) {
        try {
          await deleteAdminBanner(id);
        } catch (deleteError) {
          // Already gone (e.g. deleted by a previous partial save): retry-safe.
          if (deleteError?.status !== 404) throw deleteError;
        }
        completedOps += 1;
        setDeletedIds((current) => current.filter((deletedId) => deletedId !== id));
      }
      for (const [index, banner] of banners.entries()) {
        const payload = toPayload(banner, index);
        const saved = banner.id
          ? await updateAdminBanner(banner.id, payload)
          : await createAdminBanner(payload);
        completedOps += 1;
        // Record the server id immediately so a retry never recreates this banner.
        setBanners((current) => current.map((item) => item.tempId === banner.tempId
          ? { ...item, id: saved.id, tempId: `banner-${saved.id}` }
          : item));
      }
      setNotice("Banner changes saved. Open or refresh the storefront to see them.");
    } catch (saveError) {
      if (completedOps > 0) {
        // Partial success: resync from the server truth instead of trusting
        // local progress, and say so plainly instead of claiming full success.
        await load().catch(() => {});
        setError(`Some changes were saved (${completedOps} of ${totalOps} operations) before a failure, so the list was reloaded from the server. Review the banners and retry the rest. (${saveError.message || "Banners could not be saved."})`);
      } else {
        setError(saveError.message || "Banners could not be saved.");
      }
    } finally {
      setSaving(false);
    }
  };

  const renderPicker = (banner) => {
    if (!picker || picker.tempId !== banner.tempId) return null;
    return (
      <div className="admin-banner-picker">
        <div className="admin-banner-picker__head">
          <span>{picker.purpose === "poster" ? "Choose a poster image" : "Choose media from the library"}</span>
          <button type="button" aria-label="Close media picker" onClick={() => setPicker(null)}><FiX aria-hidden="true" /></button>
        </div>
        {pickerLoading ? <p>Loading media…</p> : pickerItems.length === 0 ? (
          <p>No media found. Upload a file instead.</p>
        ) : (
          <div className="admin-banner-picker__grid">
            {pickerItems.map((media) => (
              <button
                key={media.id}
                type="button"
                className="admin-banner-picker__item"
                onClick={() => { applyAsset(banner, media, picker.purpose); setPicker(null); }}
              >
                {media.kind === "Video"
                  ? <video src={resolveBannerMediaUrl(media.url) || media.url} muted playsInline preload="metadata" />
                  : <img src={resolveBannerMediaUrl(media.url) || media.url} alt={media.altText || ""} loading="lazy" />}
                <span>{media.altText || media.mimeType || media.kind}</span>
              </button>
            ))}
          </div>
        )}
      </div>
    );
  };

  return (
    <div className="admin-banners-page">
      <Link className="admin-banners-back" to="/admin"><FiArrowLeft aria-hidden="true" /> Admin overview</Link>
      <header className="admin-banners-heading">
        <div>
          <p className="admin-eyebrow">Storefront content</p>
          <h1>Hero banners</h1>
          <p>Add campaign slides, edit their content, and choose an image or video.</p>
        </div>
        <div className="admin-banners-heading__actions">
          <button className="admin-banners-add" type="button" onClick={addBanner}><FiPlus aria-hidden="true" /> Add banner</button>
          <button className="admin-banners-save" type="button" onClick={save} disabled={saving || loading}>{saving ? "Saving…" : <><FiSave aria-hidden="true" /> Save changes</>}</button>
        </div>
      </header>

      <p className="admin-banners-note">Banners are saved on the server and shown on the storefront when visible and inside their schedule. Older browser-only banners are left untouched.</p>
      {notice && <p className="admin-banners-feedback" role="status">{notice}</p>}
      {error && <p className="admin-banners-error" role="alert">{error}</p>}

      {loading ? <p className="admin-banners-note">Loading banners…</p> : banners.length === 0 && !error ? (
        <p className="admin-banners-note">No banners yet. Add your first banner above.</p>
      ) : null}

      <div className="admin-banners-list">
        {banners.map((banner, index) => {
          const isVideo = banner.mediaKind === "Video";
          const mediaType = isVideo ? "video" : "image";
          return (
            <article className={`admin-banner-card${banner.enabled ? "" : " is-disabled"}`} key={banner.tempId}>
              <div className="admin-banner-card__top">
                <div><span className="admin-banner-index">{String(index + 1).padStart(2, "0")}</span><div><h2>{banner.eyebrow || "Untitled banner"}</h2><p>{banner.enabled ? "Visible on the home page" : "Hidden from the home page"}</p></div></div>
                <div className="admin-banner-actions">
                  <button type="button" aria-label={`Move ${banner.eyebrow} up`} disabled={index === 0} onClick={() => moveBanner(index, -1)}><FiArrowUp aria-hidden="true" /></button>
                  <button type="button" aria-label={`Move ${banner.eyebrow} down`} disabled={index === banners.length - 1} onClick={() => moveBanner(index, 1)}><FiArrowDown aria-hidden="true" /></button>
                  <button className="admin-banner-toggle" type="button" onClick={() => updateBanner(banner.tempId, { enabled: !banner.enabled })}>{banner.enabled ? <FiEyeOff aria-hidden="true" /> : <FiEye aria-hidden="true" />}{banner.enabled ? "Hide" : "Show"}</button>
                  <button className="admin-banner-delete" type="button" aria-label={`Delete ${banner.eyebrow}`} onClick={() => removeBanner(banner)}><FiTrash2 aria-hidden="true" /></button>
                </div>
              </div>

              <div className="admin-banner-card__body">
                <div className="admin-banner-preview">
                  {banner.mediaUrl && isVideo ? <video src={banner.mediaUrl} poster={banner.posterUrl || undefined} muted controls playsInline preload="metadata" /> : banner.mediaUrl ? <img src={banner.mediaUrl} alt={banner.alt || "Banner preview"} /> : <div className="admin-banner-preview__empty">Choose an image or video to preview this banner</div>}
                  <span>{busyBanner === banner.tempId ? "Uploading media…" : `${isVideo ? "Video" : "Image"} preview`}</span>
                  {isVideo && banner.posterUrl && <img className="admin-banner-poster-thumb" src={banner.posterUrl} alt="Video poster preview" />}
                </div>
                <div className="admin-banner-fields">
                  <label><span>Brand line</span><input value={banner.eyebrow} maxLength={60} onChange={(event) => updateBanner(banner.tempId, { eyebrow: event.target.value })} /></label>
                  <label><span>Headline <small>Use a new line to split it</small></span><textarea rows="3" value={banner.title} maxLength={256} onChange={(event) => updateBanner(banner.tempId, { title: event.target.value })} /></label>
                  <label><span>Supporting text <small>Use a new line to split it</small></span><textarea rows="2" value={banner.description} maxLength={1000} onChange={(event) => updateBanner(banner.tempId, { description: event.target.value })} /></label>
                  <div className="admin-banner-fields__row">
                    <label><span>Button label</span><input value={banner.buttonLabel} maxLength={64} onChange={(event) => updateBanner(banner.tempId, { buttonLabel: event.target.value })} /></label>
                    <label><span>Destination</span>
                      <select value={banner.destinationKind} onChange={(event) => updateBanner(banner.tempId, { destinationKind: event.target.value })}>
                        <option value="link">Link path</option>
                        <option value="category">Category</option>
                        <option value="collection">Collection</option>
                        <option value="none">No destination</option>
                      </select>
                    </label>
                  </div>
                  {banner.destinationKind === "link" && <label><span>Button destination</span><input value={banner.ctaLink} placeholder="/category/fragrances" onChange={(event) => updateBanner(banner.tempId, { ctaLink: event.target.value })} /></label>}
                  {banner.destinationKind === "category" && (
                    <label><span>Category</span>
                      <select value={banner.categoryId ?? ""} onChange={(event) => updateBanner(banner.tempId, { categoryId: event.target.value ? Number(event.target.value) : null })}>
                        <option value="">Select a category</option>
                        {categories.map((category) => <option key={category.id} value={category.id}>{category.name}</option>)}
                      </select>
                    </label>
                  )}
                  {banner.destinationKind === "collection" && (
                    <label><span>Collection</span>
                      <select value={banner.collectionId ?? ""} onChange={(event) => updateBanner(banner.tempId, { collectionId: event.target.value ? Number(event.target.value) : null })}>
                        <option value="">Select a collection</option>
                        {collections.map((collection) => <option key={collection.id} value={collection.id}>{collection.name}</option>)}
                      </select>
                    </label>
                  )}
                  <label><span>Image description</span><input value={banner.alt || ""} maxLength={160} onChange={(event) => updateBanner(banner.tempId, { alt: event.target.value })} /></label>
                  <div className="admin-banner-fields__row">
                    <label className="admin-banner-upload"><FiUpload aria-hidden="true" /><span>Upload {isVideo ? "video" : "image"}</span><input type="file" accept="image/png,image/jpeg,image/gif,image/webp,video/mp4,video/webm" onChange={(event) => { handleUpload(banner, event.target.files?.[0], "primary"); event.target.value = ""; }} /></label>
                    <button type="button" className="admin-banner-picker-open" onClick={() => openPicker(banner, "primary")}>Choose from library</button>
                  </div>
                  {banner.mediaAssetId && <button type="button" className="admin-banner-clear" onClick={() => updateBanner(banner.tempId, { mediaAssetId: null, mediaUrl: "", mediaKind: "Image", posterMediaAssetId: null, posterUrl: "" })}>Remove media</button>}
                  {isVideo && (
                    <>
                      <div className="admin-banner-fields__row">
                        <label className="admin-banner-upload"><FiUpload aria-hidden="true" /><span>Upload poster image</span><input type="file" accept="image/png,image/jpeg,image/gif,image/webp" onChange={(event) => { handleUpload(banner, event.target.files?.[0], "poster"); event.target.value = ""; }} /></label>
                        <button type="button" className="admin-banner-picker-open" onClick={() => openPicker(banner, "poster")}>Choose poster</button>
                      </div>
                      {banner.posterMediaAssetId && <button type="button" className="admin-banner-clear" onClick={() => updateBanner(banner.tempId, { posterMediaAssetId: null, posterUrl: "" })}>Remove poster</button>}
                    </>
                  )}
                  <small className="admin-banner-hint">{isVideo ? "MP4 or WebM up to 50 MB. The storefront plays it muted and loops it while its slide is active; the poster shows before playback." : "Images are compressed before upload · choose an image up to 12 MB. Videos up to 50 MB are uploaded as-is."}</small>
                  <div className="admin-banner-fields__row">
                    <label><span>Text alignment</span>
                      <select value={banner.contentAlignment} onChange={(event) => updateBanner(banner.tempId, { contentAlignment: event.target.value })}>
                        <option value="left">Left</option>
                        <option value="center">Center</option>
                        <option value="right">Right</option>
                      </select>
                    </label>
                    <label><span>Overlay opacity (0–100)</span><input type="number" min="0" max="100" value={banner.overlayOpacity} onChange={(event) => updateBanner(banner.tempId, { overlayOpacity: event.target.value })} /></label>
                  </div>
                  <div className="admin-banner-fields__row">
                    <label><span>Starts at</span><input type="datetime-local" value={toLocalInput(banner.startsAt)} onChange={(event) => updateBanner(banner.tempId, { startsAt: event.target.value ? new Date(event.target.value).toISOString() : null })} /></label>
                    <label><span>Ends at</span><input type="datetime-local" value={toLocalInput(banner.endsAt)} onChange={(event) => updateBanner(banner.tempId, { endsAt: event.target.value ? new Date(event.target.value).toISOString() : null })} /></label>
                  </div>
                  <div className="admin-banner-show-row">
                    <label><input type="checkbox" checked={banner.showEyebrow} onChange={(event) => updateBanner(banner.tempId, { showEyebrow: event.target.checked })} /> Brand line</label>
                    <label><input type="checkbox" checked={banner.showTitle} onChange={(event) => updateBanner(banner.tempId, { showTitle: event.target.checked })} /> Headline</label>
                    <label><input type="checkbox" checked={banner.showDescription} onChange={(event) => updateBanner(banner.tempId, { showDescription: event.target.checked })} /> Supporting text</label>
                    <label><input type="checkbox" checked={banner.showButton} onChange={(event) => updateBanner(banner.tempId, { showButton: event.target.checked })} /> Button</label>
                  </div>
                  {renderPicker(banner)}
                </div>
              </div>
            </article>
          );
        })}
      </div>
    </div>
  );
}

export default AdminBannersPage;
