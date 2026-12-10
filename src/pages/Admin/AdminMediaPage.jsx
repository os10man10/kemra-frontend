import { useCallback, useEffect, useRef, useState } from "react";
import { Link } from "react-router-dom";
import {
  FiArrowLeft,
  FiCheck,
  FiCopy,
  FiImage,
  FiSearch,
  FiTrash2,
  FiUpload,
  FiX,
} from "react-icons/fi";
import { getCsrfToken } from "../../services/auth";
import {
  deleteAdminMedia,
  listAdminMedia,
  updateAdminMediaAltText,
} from "../../services/adminMedia";

const ADMIN_MEDIA_PATH = "/api/v1/admin/media";
const PAGE_SIZE = 24;
// Mirrors the backend video ceiling (Phase 2D); image uploads keep the existing
// behaviour (no new client-side image limit is imposed here).
const MAX_VIDEO_BYTES = 50 * 1024 * 1024;
const KIND_FILTERS = [
  { value: "Image", label: "Images" },
  { value: "Video", label: "Videos" },
  { value: "All", label: "All" },
];

function usageCount(media) {
  return Number(media.usageCount ?? (
    Number(media.productImageCount || 0)
    + Number(media.categoryImageCount || 0)
    + Number(media.collectionImageCount || 0)
    + Number(media.bannerMediaCount || 0)
    + Number(media.bannerPosterCount || 0)
  ));
}

function isVideoMedia(media) {
  return media?.kind === "Video" || String(media?.mimeType || "").toLowerCase().startsWith("video/");
}

function isVideoFile(file) {
  const type = String(file?.type || "").toLowerCase();
  const name = String(file?.name || "").toLowerCase();
  return type.startsWith("video/") || name.endsWith(".mp4") || name.endsWith(".webm");
}

function isImageFile(file) {
  const type = String(file?.type || "").toLowerCase();
  const name = String(file?.name || "").toLowerCase();
  return type.startsWith("image/") || /\.(png|jpe?g|gif|webp)$/.test(name);
}

// Breakdown rows for the inspector, in display order. Only counts actually
// present in the API payload are shown (banner counts included when available).
const USAGE_COUNT_FIELDS = [
  ["productImageCount", "Product images"],
  ["categoryImageCount", "Categories"],
  ["collectionImageCount", "Collections"],
  ["bannerMediaCount", "Banner media"],
  ["bannerPosterCount", "Banner posters"],
];

function usageBreakdown(media) {
  return USAGE_COUNT_FIELDS
    .filter(([field]) => typeof media?.[field] === "number" && Number.isFinite(media[field]))
    .map(([field, label]) => ({ label, value: media[field] }));
}

function formatBytes(bytes) {
  const amount = Number(bytes);
  if (!Number.isFinite(amount) || amount < 0) return "Size unavailable";
  if (amount < 1024) return `${amount} B`;
  if (amount < 1024 * 1024) return `${(amount / 1024).toFixed(1)} KB`;
  return `${(amount / (1024 * 1024)).toFixed(1)} MB`;
}

function formatDate(value) {
  const date = new Date(value);
  return Number.isNaN(date.getTime())
    ? "Date unavailable"
    : new Intl.DateTimeFormat("en-EG", { day: "numeric", month: "short", year: "numeric" }).format(date);
}

function responseMessage(status, payload) {
  return payload?.detail || payload?.title || (
    status === 401 ? "Your Owner session has expired."
      : status === 403 ? "This account cannot manage media."
        : status === 409 ? "This media asset is in use and cannot be deleted."
          : "The media request could not be completed."
  );
}

export default function AdminMediaPage() {
  const [items, setItems] = useState([]);
  const [total, setTotal] = useState(0);
  const [totalPages, setTotalPages] = useState(0);
  const [page, setPage] = useState(1);
  const [search, setSearch] = useState("");
  const [kind, setKind] = useState("Image");
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [uploading, setUploading] = useState(false);
  const [uploadProgress, setUploadProgress] = useState(0);
  const [selected, setSelected] = useState(null);
  const [altDraft, setAltDraft] = useState("");
  const [savingAlt, setSavingAlt] = useState(false);
  const [deletingId, setDeletingId] = useState(null);
  const fileRef = useRef(null);

  const load = useCallback(async (signal) => {
    setLoading(true);
    setError("");
    try {
      const response = await listAdminMedia({ page, pageSize: PAGE_SIZE, search, kind, signal });
      setItems(response.items || []);
      setTotal(Number(response.total) || 0);
      setTotalPages(Number(response.totalPages) || 0);
    } catch (loadError) {
      if (loadError?.name !== "AbortError") {
        setError(loadError.message || "Media could not be loaded.");
        setItems([]);
      }
    } finally {
      if (!signal?.aborted) setLoading(false);
    }
  }, [page, search, kind]);

  useEffect(() => {
    const controller = new AbortController();
    // eslint-disable-next-line react-hooks/set-state-in-effect
    load(controller.signal);
    return () => controller.abort();
  }, [load]);

  function selectMedia(media) {
    setSelected(media);
    setAltDraft(media.altText || "");
    setError("");
  }

  async function onUpload(event) {
    const file = event.target.files?.[0];
    if (!file) return;
    if (!isImageFile(file) && !isVideoFile(file)) {
      setError("Choose an image or an MP4/WebM video file.");
      if (fileRef.current) fileRef.current.value = "";
      return;
    }
    if (isVideoFile(file) && file.size > MAX_VIDEO_BYTES) {
      setError("Choose a video smaller than 50 MB.");
      if (fileRef.current) fileRef.current.value = "";
      return;
    }
    setUploading(true);
    setUploadProgress(0);
    setError("");
    setNotice("");
    try {
      const csrfToken = await getCsrfToken();
      const form = new FormData();
      form.append("file", file);
      await new Promise((resolve, reject) => {
        const xhr = new XMLHttpRequest();
        xhr.open("POST", ADMIN_MEDIA_PATH);
        xhr.withCredentials = true;
        xhr.setRequestHeader("Accept", "application/json");
        xhr.setRequestHeader("X-CSRF-TOKEN", csrfToken);
        xhr.upload.onprogress = (eventProgress) => {
          if (eventProgress.lengthComputable) setUploadProgress(Math.round((eventProgress.loaded / eventProgress.total) * 100));
        };
        xhr.onload = () => {
          let payload = null;
          try { payload = JSON.parse(xhr.responseText); } catch { /* Keep the status-based message. */ }
          if (xhr.status >= 200 && xhr.status < 300) resolve();
          else reject(new Error(responseMessage(xhr.status, payload)));
        };
        xhr.onerror = () => reject(new Error("Media upload failed. Check your connection and try again."));
        xhr.send(form);
      });
      setNotice(isVideoFile(file) ? "Video uploaded." : "Image uploaded.");
      // A freshly uploaded video is invisible under the default Image filter:
      // switch to "All" so the result is immediately visible.
      if (isVideoFile(file) && kind === "Image") setKind("All");
      if (page !== 1) setPage(1);
      else await load();
    } catch (uploadError) {
      setError(uploadError.message || "Media upload failed.");
    } finally {
      setUploading(false);
      setUploadProgress(0);
      if (fileRef.current) fileRef.current.value = "";
    }
  }

  async function saveAltText() {
    if (!selected || altDraft === (selected.altText || "")) return;
    setSavingAlt(true);
    setError("");
    setNotice("");
    try {
      const updated = await updateAdminMediaAltText(selected.id, altDraft);
      setSelected(updated);
      setAltDraft(updated.altText || "");
      setItems((current) => current.map((item) => item.id === updated.id ? { ...item, ...updated } : item));
      setNotice("Image description saved.");
    } catch (saveError) {
      setError(saveError.message || "Image description could not be saved.");
    } finally {
      setSavingAlt(false);
    }
  }

  async function remove(media) {
    if (usageCount(media) > 0 || deletingId !== null) return;
    if (!window.confirm("Delete this image permanently? This cannot be undone.")) return;
    setDeletingId(media.id);
    setError("");
    setNotice("");
    try {
      await deleteAdminMedia(media.id);
      setNotice("Image deleted.");
      if (selected?.id === media.id) setSelected(null);
      const remainingItems = items.filter((item) => item.id !== media.id).length;
      if (remainingItems === 0 && page > 1) setPage((current) => current - 1);
      else await load();
    } catch (deleteError) {
      setError(deleteError.message || "Image could not be deleted.");
    } finally {
      setDeletingId(null);
    }
  }

  async function copyUrl() {
    if (!selected?.url) return;
    try {
      await navigator.clipboard.writeText(new URL(selected.url, window.location.origin).toString());
      setNotice("Image URL copied.");
    } catch {
      setError("The image URL could not be copied in this browser.");
    }
  }

  const currentPage = totalPages === 0 ? 0 : page;

  return (
    <main className="admin-page admin-media-page">
      <Link className="admin-media-back" to="/admin"><FiArrowLeft aria-hidden="true" /> Admin overview</Link>

      <header className="admin-media-heading">
        <div>
          <p className="admin-eyebrow">CONTENT</p>
          <h1>Media library</h1>
          <p>Upload, find and manage the images and videos used across your store.</p>
        </div>
        <div className="admin-media-total"><FiImage aria-hidden="true" /><strong>{total}</strong><span>{total === 1 ? "file" : "files"}</span></div>
      </header>

      <section className="admin-media-toolbar" aria-label="Media tools">
        <label className="admin-media-search">
          <FiSearch aria-hidden="true" />
          <span className="admin-media-sr-only">Search media</span>
          <input type="search" placeholder="Search by description, format or URL" value={search} onChange={(event) => { setPage(1); setSearch(event.target.value); }} />
        </label>
        <div className="admin-media-kind-filter" role="group" aria-label="Filter media by kind">
          {KIND_FILTERS.map((filter) => (
            <button key={filter.value} type="button" className={kind === filter.value ? "is-active" : ""} aria-pressed={kind === filter.value} onClick={() => { setPage(1); setKind(filter.value); }}>
              {filter.label}
            </button>
          ))}
        </div>
        <input ref={fileRef} className="admin-media-file-input" type="file" accept="image/png,image/jpeg,image/gif,image/webp,video/mp4,video/webm" onChange={onUpload} disabled={uploading} aria-label="Choose an image or video to upload" />
        <button className="admin-media-upload" type="button" onClick={() => fileRef.current?.click()} disabled={uploading}>
          <FiUpload aria-hidden="true" /> {uploading ? "Uploading…" : "Upload media"}
        </button>
        {uploading && <div className="admin-media-progress" role="status"><progress value={uploadProgress} max="100" /><span>{uploadProgress}%</span></div>}
      </section>

      {error && <p role="alert" className="admin-media-alert is-error">{error}</p>}
      {notice && <p role="status" className="admin-media-alert is-success"><FiCheck aria-hidden="true" />{notice}</p>}

      <section className={`admin-media-workspace${selected ? " has-selection" : ""}`} aria-label="Media library files">
        <div className="admin-media-results">
          <div className="admin-media-results-heading">
            <h2>{search.trim() ? "Search results" : "All files"}</h2>
            <span>{total} {kind === "Video" ? (total === 1 ? "video" : "videos") : kind === "All" ? (total === 1 ? "file" : "files") : (total === 1 ? "image" : "images")}</span>
          </div>

          {loading ? (
            <div className="admin-media-loading" role="status">Loading your media…</div>
          ) : error && items.length === 0 ? (
            <div className="admin-media-empty"><FiImage aria-hidden="true" /><strong>Media couldn’t load</strong><span>{error}</span><button type="button" onClick={() => load()}>Try again</button></div>
          ) : items.length === 0 ? (
            <div className="admin-media-empty"><FiImage aria-hidden="true" /><strong>{search ? "No matching media" : "Your library is empty"}</strong><span>{search ? "Try another search, or upload a new image or video." : "Upload your first image or video to use it on products and store sections."}</span><button type="button" onClick={() => fileRef.current?.click()}><FiUpload aria-hidden="true" /> Upload media</button></div>
          ) : (
            <ul className="admin-media-grid">
              {items.map((media) => {
                const uses = usageCount(media);
                const video = isVideoMedia(media);
                const kindLabel = video ? "Video" : "Image";
                return (
                  <li className={`admin-media-card${selected?.id === media.id ? " is-selected" : ""}`} key={media.id}>
                    <button className="admin-media-preview-button" type="button" onClick={() => selectMedia(media)} aria-label={`Preview ${kindLabel.toLowerCase()} ${media.id}`} aria-pressed={selected?.id === media.id}>
                      {video
                        ? <video src={media.url} muted playsInline preload="metadata" aria-label={media.altText || ""} />
                        : <img src={media.url} alt={media.altText || ""} loading="lazy" />}
                      <span className={`admin-media-use-badge${uses ? " is-used" : ""}`}>{uses ? `Used in ${uses} ${uses === 1 ? "place" : "places"}` : "Unused"}</span>
                    </button>
                    <div className="admin-media-card-info">
                      <strong title={media.altText || `${kindLabel} ${media.id}`}>{media.altText || `${kindLabel} ${media.id}`}</strong>
                      <span>{formatBytes(media.bytes)} <i aria-hidden="true">·</i> {media.mimeType || kindLabel}</span>
                    </div>
                    <button className="admin-media-delete" type="button" onClick={() => remove(media)} disabled={uses > 0 || deletingId !== null} title={uses > 0 ? "This media is used by a product, section, collection or banner." : `Delete ${kindLabel.toLowerCase()}`}>
                      <FiTrash2 aria-hidden="true" /> Delete
                    </button>
                  </li>
                );
              })}
            </ul>
          )}

          {!loading && totalPages > 1 && <nav className="admin-media-pager" aria-label="Media pages">
            <button type="button" disabled={page <= 1} onClick={() => setPage((current) => current - 1)}>Previous</button>
            <span>Page {currentPage} of {totalPages}</span>
            <button type="button" disabled={page >= totalPages} onClick={() => setPage((current) => current + 1)}>Next</button>
          </nav>}
        </div>

        {selected && <aside className="admin-media-inspector" aria-label="Media details">
          <header><div><p className="admin-eyebrow">{isVideoMedia(selected) ? "VIDEO DETAILS" : "IMAGE DETAILS"}</p><h2>Preview</h2></div><button type="button" onClick={() => setSelected(null)} aria-label="Close media details"><FiX aria-hidden="true" /></button></header>
          {isVideoMedia(selected)
            ? <video className="admin-media-inspector-image admin-media-inspector-video" src={selected.url} controls playsInline preload="metadata" aria-label={selected.altText || ""} />
            : <img className="admin-media-inspector-image" src={selected.url} alt={selected.altText || ""} />}
          <label className="admin-media-alt-label">Alt text
            <input maxLength={256} value={altDraft} onChange={(event) => setAltDraft(event.target.value)} placeholder="Describe this image for accessibility" />
          </label>
          <button className="admin-media-save-alt" type="button" onClick={saveAltText} disabled={savingAlt || altDraft === (selected.altText || "")}>{savingAlt ? "Saving…" : "Save description"}</button>
          <dl className="admin-media-details">
            <div><dt>File size</dt><dd>{formatBytes(selected.bytes)}</dd></div>
            <div><dt>Type</dt><dd>{selected.kind || (isVideoMedia(selected) ? "Video" : "Image")}</dd></div>
            <div><dt>Dimensions</dt><dd>{selected.width && selected.height ? `${selected.width} × ${selected.height} px` : "Unavailable"}</dd></div>
            <div><dt>Format</dt><dd>{selected.mimeType || "Unknown"}</dd></div>
            <div><dt>Uploaded</dt><dd>{formatDate(selected.createdAt)}</dd></div>
            <div><dt>Usage</dt><dd>{usageCount(selected) ? `Used in ${usageCount(selected)} places` : "Unused"}</dd></div>
            {usageBreakdown(selected).map((row) => (
              <div key={row.label}><dt>{row.label}</dt><dd>{row.value}</dd></div>
            ))}
          </dl>
          <button className="admin-media-copy" type="button" onClick={copyUrl}><FiCopy aria-hidden="true" /> Copy media URL</button>
          {usageCount(selected) > 0 && <p className="admin-media-use-note">This {isVideoMedia(selected) ? "video" : "image"} is attached to store content (products, sections, collections or banners), so it can’t be deleted until it is removed there.</p>}
          <button className="admin-media-delete admin-media-inspector-delete" type="button" onClick={() => remove(selected)} disabled={usageCount(selected) > 0 || deletingId !== null}>
            <FiTrash2 aria-hidden="true" /> {deletingId === selected.id ? "Deleting…" : `Delete ${isVideoMedia(selected) ? "video" : "image"}`}
          </button>
        </aside>}
      </section>
    </main>
  );
}
