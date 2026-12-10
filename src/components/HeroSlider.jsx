import { useCallback, useEffect, useRef, useState } from "react";
import { Swiper, SwiperSlide } from "swiper/react";
import "swiper/css";
import "swiper/css/pagination";
import { Autoplay, Pagination } from "swiper/modules";
import { Link } from "react-router-dom";
import { getAdminBannerMediaUrl, getAdminBanners, isValidBannerLink } from "../pages/Admin/adminBanners";
import { listPublicBanners, resolveBannerMediaUrl } from "../services/adminBanners";

function legacyBanners() {
  return getAdminBanners().filter((banner) => banner.enabled);
}

function destHref(banner) {
  if (banner.ctaLink && isValidBannerLink(banner.ctaLink)) return banner.ctaLink.trim();
  if (banner.categorySlug) return `/category/${encodeURIComponent(banner.categorySlug)}`;
  if (banner.collectionSlug) return `/collection/${encodeURIComponent(banner.collectionSlug)}`;
  // A banner without a destination has nothing to link to: return null so the
  // caller renders a non-navigating label instead of a dead "/" link.
  return null;
}

function alignmentStyle(banner) {
  if (banner.contentAlignment === "center") return { left: "50%", transform: "translateX(-50%)", textAlign: "center" };
  if (banner.contentAlignment === "right") return { left: "auto", right: "5.8%", textAlign: "right" };
  return banner.contentAlignment ? { textAlign: "left" } : undefined;
}

function fromApiBanner(banner) {
  const mediaUrl = resolveBannerMediaUrl(banner.mediaUrl);
  return {
    id: `banner-${banner.id}`,
    eyebrow: banner.eyebrow || "",
    title: banner.title || "",
    description: banner.subtitle || "",
    buttonLabel: banner.ctaLabel || "Shop Now",
    href: destHref(banner),
    image: banner.mediaKind === "Video" ? "" : mediaUrl,
    mediaUrl,
    posterUrl: resolveBannerMediaUrl(banner.posterUrl),
    mediaType: banner.mediaKind === "Video" ? "video" : "image",
    alt: banner.altText || "",
    contentAlignment: banner.contentAlignment || "left",
    overlayOpacity: banner.overlayOpacity,
    showEyebrow: banner.showEyebrow !== false,
    showTitle: banner.showTitle !== false,
    showDescription: banner.showDescription !== false,
    showButton: banner.showButton !== false,
  };
}

function HeroSlider() {
  const [banners, setBanners] = useState(() => legacyBanners());
  const [fromApi, setFromApi] = useState(false);
  const [activeBannerId, setActiveBannerId] = useState(null);
  const videoRefs = useRef(new Map());
  const initialBannersRef = useRef(banners);

  // Prefer backend banners (Phase 2E-2b/2E-3). A successful response is
  // authoritative even when empty: no server banners means no hero. Only a
  // failed request keeps the untouched pre-existing browser-local banners.
  useEffect(() => {
    let cancelled = false;
    listPublicBanners()
      .then((items) => {
        if (cancelled) return;
        setFromApi(true);
        setBanners(items.map(fromApiBanner));
      })
      .catch(() => { /* keep the legacy local banners already in state */ });
    return () => { cancelled = true; };
  }, []);

  useEffect(() => {
    if (fromApi) return undefined;
    let cancelled = false;
    const objectUrls = [];

    Promise.all(initialBannersRef.current.map(async (banner) => {
      if (!banner.mediaId) return banner;
      try {
        const mediaUrl = await getAdminBannerMediaUrl(banner.mediaId);
        if (mediaUrl) objectUrls.push(mediaUrl);
        return mediaUrl ? { ...banner, mediaUrl } : banner;
      } catch {
        return banner;
      }
    })).then((resolvedBanners) => {
      if (!cancelled) setBanners(resolvedBanners);
      else objectUrls.forEach((url) => URL.revokeObjectURL(url));
    });

    return () => {
      cancelled = true;
      objectUrls.forEach((url) => URL.revokeObjectURL(url));
    };
  }, [fromApi]);

  useEffect(() => {
    videoRefs.current.forEach((video, bannerId) => {
      if (!video) return;
      if (bannerId === activeBannerId) video.play().catch(() => {});
      else video.pause();
    });
  }, [activeBannerId, banners]);

  const activateSlide = useCallback((swiper) => {
    setActiveBannerId(banners[swiper.realIndex]?.id || null);
  }, [banners]);

  if (banners.length === 0) return null;

  return (
    <div className="hero">
      <div className="container">
        <Swiper
          loop={banners.length > 1}
          autoplay={banners.length > 1 ? { delay: 5000, disableOnInteraction: false } : false}
          pagination={banners.length > 1}
          modules={[Pagination, Autoplay]}
          onSwiper={activateSlide}
          onSlideChange={activateSlide}
          className="mySwiper"
        >
          {banners.map((banner, index) => {
            const src = banner.mediaUrl || banner.image;
            const isActive = activeBannerId === banner.id;
            const href = banner.href === undefined
              ? (isValidBannerLink(banner.link) ? banner.link.trim() : "/")
              : banner.href;
            return (
              <SwiperSlide key={banner.id}>
                {banner.overlayOpacity != null && (
                  <div
                    className="hero-overlay"
                    style={{ backgroundColor: `rgba(0, 0, 0, ${Math.min(100, Math.max(0, banner.overlayOpacity)) / 100})` }}
                    aria-hidden="true"
                  />
                )}
                <div className="content" style={alignmentStyle(banner)}>
                  {banner.showEyebrow !== false && <h4>{banner.eyebrow}</h4>}
                  {banner.showTitle !== false && <h3>{String(banner.title || "").split("\n").map((line, lineIndex) => (
                    <span key={`${banner.id}-title-${lineIndex}`}>{line}<br /></span>
                  ))}</h3>}
                  {banner.showDescription !== false && <p>{String(banner.description || "").split("\n").map((line, lineIndex, lines) => (
                    <span key={`${banner.id}-description-${lineIndex}`}>{line}{lineIndex < lines.length - 1 && <br />}</span>
                  ))}</p>}
                  {banner.showButton !== false && (href
                    ? <Link to={href} className="btn">{banner.buttonLabel || "Shop Now"}</Link>
                    : <span className="btn" aria-disabled="true">{banner.buttonLabel || "Shop Now"}</span>)}
                </div>
                {banner.mediaType === "video" && src ? (
                  <video
                    ref={(element) => {
                      if (element) videoRefs.current.set(banner.id, element);
                      else videoRefs.current.delete(banner.id);
                    }}
                    src={src}
                    poster={banner.posterUrl || undefined}
                    muted
                    loop
                    playsInline
                    preload={isActive ? "auto" : "none"}
                    aria-label={banner.alt || banner.eyebrow || "Kemra campaign video"}
                  />
                ) : src ? (
                  <img
                    src={src}
                    alt={banner.alt || banner.eyebrow || "Kemra collection"}
                    fetchPriority={index === 0 ? "high" : undefined}
                    loading={index === 0 ? "eager" : "lazy"}
                    decoding="async"
                  />
                ) : null}
              </SwiperSlide>
            );
          })}
        </Swiper>
      </div>
    </div>
  );
}

export default HeroSlider;
