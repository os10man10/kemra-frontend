import { Link, useLocation } from "react-router-dom";
import { useEffect, useState } from "react";
import { getProductCategories } from "../services/products";
import { FaFacebookF, FaInstagram, FaTiktok, FaWhatsapp } from "react-icons/fa6";

import { isWebUrl } from "../pages/Admin/adminStoreSettings";
import { emptyServerStoreSettings, getPublicStoreSettings } from "../services/storeSettings";
import "./SiteFooter.css";

const socialDefinitions = [
  { key: "instagram", label: "Instagram", icon: <FaInstagram /> },
  { key: "facebook", label: "Facebook", icon: <FaFacebookF /> },
  { key: "whatsapp", label: "WhatsApp", icon: <FaWhatsapp /> },
  { key: "tiktok", label: "TikTok", icon: <FaTiktok /> },
];

function SiteFooter() {
  const { pathname } = useLocation();
  const [settings, setSettings] = useState(emptyServerStoreSettings);
  const socialLinks = socialDefinitions
    .map((social) => ({ ...social, href: settings.socials?.[social.key] }))
    .filter((social) => Boolean(social.href) && isWebUrl(social.href));
  const [collections, setCollections] = useState([]);
  useEffect(() => {
    const c = new AbortController();
    Promise.allSettled([
      getProductCategories({ signal: c.signal }),
      getPublicStoreSettings({ signal: c.signal }),
    ]).then(([categoryResult, settingsResult]) => {
      if (c.signal.aborted) return;
      if (categoryResult.status === "fulfilled") setCollections(categoryResult.value);
      if (settingsResult.status === "fulfilled") setSettings(settingsResult.value);
    });
    return () => c.abort();
  }, []);

  if (pathname === "/login") return null;

  return (
    <footer className="site-footer">
      <div className="site-footer__main">
        <div className="site-footer__brand">
          <Link className="site-footer__logo-link" to="/" aria-label="Kemra home">
            <img src="/kemra-logo.svg" alt="Kemra" />
            <span>KEMRA</span>
          </Link>
          <p>{settings.footerDescription}</p>
        </div>

        <nav className="site-footer__nav" aria-label="Footer navigation">
          <h2>Explore</h2>
          {collections.map((collection) => (
            <Link key={collection.slug} to={`/category/${collection.slug}`}>
              {collection.name}
            </Link>
          ))}
          <Link to="/about">About</Link>
          <Link to="/contact">Contact</Link>
        </nav>

        <div className="site-footer__social">
          <h2>Stay connected</h2>
          <p>Follow Kemra and discover what’s new.</p>
          <div className="site-footer__social-links">
            {socialLinks.map((social) => (
              <a
                href={social.href}
                key={social.label}
                target="_blank"
                rel="noopener noreferrer"
                aria-label={social.label}
                title={social.label}
              >
                {social.icon}
              </a>
            ))}
          </div>
        </div>
      </div>

      <div className="site-footer__bottom">
        <span>© {new Date().getFullYear()} Kemra. All rights reserved.</span>
        <span>Crafted with meaning.</span>
      </div>
    </footer>
  );
}

export default SiteFooter;
