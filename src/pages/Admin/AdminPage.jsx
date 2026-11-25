import { useEffect, useState } from "react";
import { Link, NavLink } from "react-router-dom";
import { FiArrowRight } from "react-icons/fi";
import {
  FiArrowLeft,
  FiArrowUpRight,
  FiAlertCircle,
  FiClock,
  FiGrid,
  FiImage,
  FiLayers,
  FiMenu,
  FiPackage,
  FiShield,
  FiShoppingBag,
  FiSettings,
  FiTag,
  FiX,
} from "react-icons/fi";
import { comingSoonCategories } from "../../data/storeCategories";
import { getAdminBanners } from "./adminBanners";
import { getAdminCollections } from "./adminCollections";
import { getAdminOrders } from "./adminOrders";
import { getLowStockThreshold, isProductLowStock, isProductOutOfStock } from "./adminCatalog";
import { getProducts } from "../../services/products";
import "./AdminPage.css";

const dashboardSections = [
  {
    title: "Products",
    description: "Add products, update prices, manage options, and control availability.",
    status: "Available",
    icon: <FiPackage aria-hidden="true" />,
  },
  {
    title: "Orders",
    description: "Review new orders and follow each one through fulfillment.",
    status: "Preview",
    icon: <FiShoppingBag aria-hidden="true" />,
  },
  {
    title: "Hero banners",
    description: "Change campaign images, text, links, and the order of the slides.",
    status: "Available",
    icon: <FiImage aria-hidden="true" />,
  },
  {
    title: "Collections",
    description: "Choose which collections appear in navigation and on the home page.",
    status: "Available",
    icon: <FiLayers aria-hidden="true" />,
  },
];

function AdminPage() {
  const [productSummary, setProductSummary] = useState({ status: "loading", products: [] });
  const [isMenuOpen, setIsMenuOpen] = useState(false);
  const banners = getAdminBanners();
  const collections = getAdminCollections();
  const orders = getAdminOrders();
  const activeBannerCount = banners.filter((banner) => banner.enabled).length;
  const newOrderCount = orders.filter((order) => order.fulfillmentStatus === "New").length;
  const lowStockCount = productSummary.status === "ready"
    ? productSummary.products.filter(isProductLowStock).length
    : undefined;
  const outOfStockCount = productSummary.status === "ready"
    ? productSummary.products.filter(isProductOutOfStock).length
    : undefined;

  useEffect(() => {
    const controller = new AbortController();
    getProducts({ signal: controller.signal })
      .then((loadedProducts) => setProductSummary({ status: "ready", products: loadedProducts }))
      .catch((error) => {
        if (error.name !== "AbortError") setProductSummary({ status: "error", products: [] });
      });
    return () => controller.abort();
  }, []);

  useEffect(() => {
    if (!isMenuOpen) return undefined;
    const closeOnEscape = (event) => {
      if (event.key === "Escape") setIsMenuOpen(false);
    };
    window.addEventListener("keydown", closeOnEscape);
    return () => window.removeEventListener("keydown", closeOnEscape);
  }, [isMenuOpen]);

  const closeMenu = () => setIsMenuOpen(false);

  return (
    <div className="admin-shell">
      <aside className="admin-sidebar" aria-label="Admin navigation">
        <div className="admin-sidebar__header">
          <Link className="admin-brand" to="/admin" aria-label="Kemra admin overview" onClick={closeMenu}>
            <img className="admin-brand__mark" src="/kemra-logo.svg" alt="" />
            <span>
              <strong>KEMRA</strong>
              <small>STORE ADMIN</small>
            </span>
          </Link>
          <button
            className="admin-menu-toggle"
            type="button"
            aria-controls="admin-nav"
            aria-expanded={isMenuOpen}
            aria-label={isMenuOpen ? "Close admin menu" : "Open admin menu"}
            onClick={() => setIsMenuOpen((open) => !open)}
          >
            {isMenuOpen ? <FiX aria-hidden="true" /> : <FiMenu aria-hidden="true" />}
            <span>{isMenuOpen ? "Close" : "Menu"}</span>
          </button>
        </div>

        <p className="admin-sidebar__label">Workspace</p>
        <nav className={`admin-nav${isMenuOpen ? " is-open" : ""}`} id="admin-nav" aria-label="Admin sections">
          <NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin" end onClick={closeMenu}>
            <FiGrid aria-hidden="true" />
            <span>Overview</span>
          </NavLink>
          <NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/products" onClick={closeMenu}>
            <FiPackage aria-hidden="true" />
            <span>Products</span>
          </NavLink>
          <NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/banners" onClick={closeMenu}>
            <FiImage aria-hidden="true" /><span>Hero banners</span>
          </NavLink>
          <NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/collections" onClick={closeMenu}>
            <FiLayers aria-hidden="true" /><span>Collections</span>
          </NavLink>
          <NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/settings" onClick={closeMenu}>
            <FiSettings aria-hidden="true" /><span>Store settings</span>
          </NavLink>
          <NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/discounts" onClick={closeMenu}>
            <FiTag aria-hidden="true" /><span>Discounts</span>
          </NavLink>
          <NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/orders" onClick={closeMenu}>
            <FiShoppingBag aria-hidden="true" /><span>Orders</span>
          </NavLink>
          <Link className="admin-mobile-store-link" to="/" onClick={closeMenu}>
            <FiArrowLeft aria-hidden="true" /><span>Back to storefront</span><FiArrowUpRight aria-hidden="true" />
          </Link>
        </nav>

        <div className="admin-sidebar__bottom">
          <span className="admin-demo-indicator"><FiShield aria-hidden="true" /> Preview mode</span>
          <Link className="admin-store-link" to="/">
            <FiArrowLeft aria-hidden="true" />
            <span>Back to storefront</span>
            <FiArrowUpRight aria-hidden="true" />
          </Link>
        </div>
      </aside>

      <div className="admin-content">
        <header className="admin-topbar">
          <div>
            <p className="admin-eyebrow">Kemra workspace</p>
            <h1>Store overview</h1>
            <p className="admin-topbar__description">Manage products, orders, and your storefront.</p>
          </div>
          <span className="admin-preview-badge"><FiClock aria-hidden="true" /> Frontend preview</span>
        </header>

        <section className="admin-stats" aria-label="Store summary">
          <Link className="admin-stat-card" to="/admin/products" aria-label={`Active products: ${productSummary.status === "ready" ? productSummary.products.length : "loading"}. Open product manager`}>
            <span className="admin-stat-card__icon"><FiGrid aria-hidden="true" /></span>
            <span className="admin-stat-card__label">Active products</span>
            <strong>{productSummary.status === "ready" ? productSummary.products.length : "—"}</strong>
            <small>{productSummary.status === "loading" ? "Loading demo catalog…" : productSummary.status === "error" ? "Catalog preview unavailable" : "Across Kemra collections"}</small>
          </Link>
          <Link className={`admin-stat-card${newOrderCount > 0 ? " is-attention" : ""}`} to="/admin/orders" aria-label={`New orders: ${newOrderCount}. Open orders`}>
            <span className="admin-stat-card__icon"><FiShoppingBag aria-hidden="true" /></span>
            <span className="admin-stat-card__label">New orders</span>
            <strong>{newOrderCount}</strong>
            <small>Demo orders needing review</small>
          </Link>
          <Link className={`admin-stat-card${lowStockCount > 0 ? " is-attention" : ""}`} to="/admin/products?inventory=low&status=active" aria-label={`Low stock products: ${lowStockCount ?? "loading"}. View low stock products`}>
            <span className="admin-stat-card__icon"><FiPackage aria-hidden="true" /></span>
            <span className="admin-stat-card__label">Low stock products</span>
            <strong>{lowStockCount === undefined ? "—" : lowStockCount}</strong>
            <small>{productSummary.status === "error" ? "Catalog preview unavailable" : `Any option: 1–${getLowStockThreshold()} pieces`}</small>
          </Link>
          <Link className={`admin-stat-card${outOfStockCount > 0 ? " is-attention" : ""}`} to="/admin/products?inventory=out&status=active" aria-label={`Out of stock products: ${outOfStockCount ?? "loading"}. View out of stock products`}>
            <span className="admin-stat-card__icon"><FiAlertCircle aria-hidden="true" /></span>
            <span className="admin-stat-card__label">Out of stock</span>
            <strong>{outOfStockCount === undefined ? "—" : outOfStockCount}</strong>
            <small>{productSummary.status === "error" ? "Catalog preview unavailable" : "No sellable stock remaining"}</small>
          </Link>
          <Link className="admin-stat-card" to="/admin/banners" aria-label={`Active hero slides: ${activeBannerCount} of ${banners.length}. Open banner manager`}>
            <span className="admin-stat-card__icon"><FiImage aria-hidden="true" /></span>
            <span className="admin-stat-card__label">Active hero slides</span>
            <strong>{activeBannerCount} of {banners.length}</strong>
            <small>Active on the home page</small>
          </Link>
        </section>

        <section className="admin-management" aria-labelledby="admin-management-title">
          <div className="admin-section-heading">
            <div>
              <p className="admin-eyebrow">Quick access</p>
              <h2 id="admin-management-title">Manage your store</h2>
            </div>
            <span className="admin-section-note">Products, orders, and storefront</span>
          </div>
          <div className="admin-tool-grid">
            {dashboardSections.map((section) => (
              <article className="admin-tool-card" key={section.title}>
                <span className="admin-tool-card__icon">{section.icon}</span>
                <span className={`admin-tool-card__status${section.status === "Preview" ? " is-preview" : ""}`}>
                  {section.status}
                </span>
                <h3>{section.title}</h3>
                <p>{section.description}</p>
                {section.title === "Products" && <Link className="admin-tool-card__link" to="/admin/products">Open product manager <FiArrowRight aria-hidden="true" /></Link>}
                {section.title === "Hero banners" && <Link className="admin-tool-card__link" to="/admin/banners">Open banner manager <FiArrowRight aria-hidden="true" /></Link>}
                {section.title === "Collections" && <Link className="admin-tool-card__link" to="/admin/collections">Manage collections <FiArrowRight aria-hidden="true" /></Link>}
                {section.title === "Orders" && <Link className="admin-tool-card__link" to="/admin/orders">Open order manager <FiArrowRight aria-hidden="true" /></Link>}
              </article>
            ))}
          </div>
        </section>

        <section className="admin-categories" aria-labelledby="admin-categories-title">
          <div className="admin-section-heading">
            <div>
              <p className="admin-eyebrow">Catalog structure</p>
              <h2 id="admin-categories-title">Kemra collections</h2>
            </div>
            <span className="admin-section-note">Current storefront setup</span>
          </div>
          <div className="admin-category-list">
            {collections.map((category) => (
              <div className="admin-category-row" key={category.slug}>
                <span>{category.name}</span>
                <small>{category.navigationEnabled ? "In navigation" : "Hidden from navigation"}{category.homeEnabled ? " · On home" : ""}</small>
              </div>
            ))}
            {comingSoonCategories.map((category) => (
              <div className="admin-category-row is-coming-soon" key={category}>
                <span>{category}</span>
                <small>Coming soon</small>
              </div>
            ))}
          </div>
        </section>

        <p className="admin-disclaimer" role="note">
          Preview only: dashboard figures use the demo catalog and orders saved in this browser. There is no live store connection yet.
        </p>
      </div>
    </div>
  );
}

export default AdminPage;
