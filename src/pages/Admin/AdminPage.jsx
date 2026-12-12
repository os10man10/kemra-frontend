import { useEffect, useState } from "react";
import { Link, NavLink } from "react-router-dom";
import {
  FiArrowLeft,
  FiArrowRight,
  FiArrowUpRight,
  FiBarChart2,
  FiBriefcase,
  FiClock,
  FiGrid,
  FiImage,
  FiInbox,
  FiLayers,
  FiMenu,
  FiPackage,
  FiShield,
  FiShoppingBag,
  FiSettings,
  FiTag,
  FiTruck,
  FiUsers,
  FiX,
} from "react-icons/fi";

import { listAdminOrders } from "./adminOrders";
import { getLowStockThreshold, isProductLowStock, isProductOutOfStock } from "./adminCatalog";
import { listAllAdminProducts } from "../../services/adminProducts";
import { listAdminDepartments } from "../../services/adminDepartments";
import { useAuth } from "../../auth/useAuth";
import "./AdminPage.css";

const dashboardSections = [
  {
    title: "Products",
    description: "Create products, organize options, pricing, and publication.",
    status: "Server managed",
    icon: <FiPackage aria-hidden="true" />,
    to: "/admin/products",
  },
  {
    title: "Departments",
    description: "Manage the main store sections and their subcategories.",
    status: "Server managed",
    icon: <FiGrid aria-hidden="true" />,
    to: "/admin/departments",
  },
  {
    title: "Media library",
    description: "Upload, find, and manage product and section images.",
    status: "Server managed",
    icon: <FiImage aria-hidden="true" />,
    to: "/admin/media",
  },
  {
    title: "Inventory",
    description: "Review stock, make adjustments, and view movement history.",
    status: "Server managed",
    icon: <FiInbox aria-hidden="true" />,
    to: "/admin/inventory",
  },
  {
    title: "Collections",
    description: "Create merchandising groups and assign products to them.",
    status: "Server managed",
    icon: <FiLayers aria-hidden="true" />,
    to: "/admin/collections",
  },
  {
    title: "Hero banners",
    description: "Edit the campaign slides shown on the storefront preview.",
    status: "Browser only",
    icon: <FiImage aria-hidden="true" />,
    to: "/admin/banners",
  },
  {
    title: "Discounts",
    description: "Create codes and manage their value, dates, and status.",
    status: "Server managed",
    icon: <FiTag aria-hidden="true" />,
    to: "/admin/discounts",
  },
  {
    title: "Orders",
    description: "Review new orders and update payment and fulfillment status.",
    status: "Server managed",
    icon: <FiShoppingBag aria-hidden="true" />,
    to: "/admin/orders",
  },
  {
    title: "Customers",
    description: "Manage customer profiles, contacts, addresses, and linked-order history.",
    status: "Server managed",
    icon: <FiUsers aria-hidden="true" />,
    to: "/admin/customers",
  },
  {
    title: "Suppliers",
    description: "Manage supplier profiles, contacts, and addresses.",
    status: "Server managed",
    icon: <FiBriefcase aria-hidden="true" />,
    to: "/admin/suppliers",
  },
  {
    title: "Analytics",
    description: "Explore sales, order, customer, and product performance.",
    status: "From latest orders",
    icon: <FiBarChart2 aria-hidden="true" />,
    to: "/admin/analytics",
  },
  {
    title: "Shipping & tracking",
    description: "Review fulfillment stages from server orders.",
    status: "From latest orders",
    icon: <FiTruck aria-hidden="true" />,
    to: "/admin/shipping",
  },
  {
    title: "Store settings",
    description: "Edit contact details, social links, and the footer description.",
    status: "Server managed",
    icon: <FiSettings aria-hidden="true" />,
    to: "/admin/settings",
  },
];

// Read permission each dashboard section needs (Owner sees everything).
// Hidden cards are a UX mirror only; backend authorization stays authoritative.
const sectionPermissions = {
  Products: "catalog.read",
  Departments: "catalog.read",
  "Media library": "media.read",
  Inventory: "catalog.read",
  Collections: "catalog.read",
  "Hero banners": "banners.read",
  Discounts: "discounts.read",
  Orders: "orders.read",
  Customers: "customers.read",
  Suppliers: "suppliers.read",
  Analytics: "orders.read",
  "Shipping & tracking": "orders.read",
  "Store settings": "settings.read",
};

function AdminPage() {
  const { roles: authRoles, permissions: authPermissions } = useAuth();
  const [productSummary, setProductSummary] = useState({ status: "loading", products: [] });
  const [isMenuOpen, setIsMenuOpen] = useState(false);
  const [orderSummary, setOrderSummary] = useState({ status: "loading", orders: [] });
  const [departmentSummary, setDepartmentSummary] = useState({ status: "loading", departments: [] });

  useEffect(() => {
    const controller = new AbortController();
    listAdminOrders({ signal: controller.signal })
      .then((orders) => { if (!controller.signal.aborted) setOrderSummary({ status: "ready", orders }); })
      .catch((error) => { if (!controller.signal.aborted && error.name !== "AbortError") setOrderSummary({ status: "error", orders: [] }); });
    listAdminDepartments({ signal: controller.signal })
      .then((departments) => { if (!controller.signal.aborted) setDepartmentSummary({ status: "ready", departments }); })
      .catch((error) => { if (!controller.signal.aborted && error.name !== "AbortError") setDepartmentSummary({ status: "error", departments: [] }); });
    return () => controller.abort();
  }, []);

  const newOrderCount = orderSummary.orders.filter((order) => order.orderStatus === "New").length;
  const mainDepartments = departmentSummary.departments.filter((department) => department.parentId == null);
  const childDepartmentCount = departmentSummary.departments.length - mainDepartments.length;
  const recentOrders = [...orderSummary.orders]
    .sort((left, right) => new Date(right.createdAt || 0) - new Date(left.createdAt || 0))
    .slice(0, 5);
  const lowStockCount = productSummary.status === "ready"
    ? productSummary.products.filter(isProductLowStock).length
    : undefined;
  const stockAlerts = productSummary.status === "ready"
    ? productSummary.products
      .filter((product) => isProductOutOfStock(product) || isProductLowStock(product))
      .sort((left, right) => Number(isProductOutOfStock(right)) - Number(isProductOutOfStock(left)) || String(left.title).localeCompare(String(right.title)))
      .slice(0, 5)
    : [];

  useEffect(() => {
    const controller = new AbortController();
    listAllAdminProducts({ signal: controller.signal })
      .then((loadedProducts) => {
        const published = loadedProducts.filter((product) => product.publicationStatus === "published");
        const withStock = published.map((product) => ({
          ...product,
          stock: product.inventoryQuantity == null ? null : Math.max(0, product.inventoryQuantity - (product.reservedQuantity || 0)),
          variants: (product.variants || []).map((variant) => ({
            ...variant,
            stock: variant.inventoryQuantity == null ? null : Math.max(0, variant.inventoryQuantity - (variant.reservedQuantity || 0)),
          })),
        }));
        setProductSummary({ status: "ready", products: withStock });
      })
      .catch((error) => {
        if (error.name !== "AbortError") setProductSummary({ status: "error", products: [] });
      });
    return () => controller.abort();
  }, []);





  useEffect(() => {
    if (!isMenuOpen) return undefined;
    const closeOnEscape = (event) => { if (event.key === "Escape") setIsMenuOpen(false); };
    window.addEventListener("keydown", closeOnEscape);
    document.body.style.overflow = "hidden";
    return () => { window.removeEventListener("keydown", closeOnEscape); document.body.style.overflow = ""; };
  }, [isMenuOpen]);
  const closeMenu = () => setIsMenuOpen(false);
  return (
    <div className="admin-shell">
      <aside className="admin-sidebar" aria-label="Admin navigation">
        <div className="admin-sidebar__header">
          <button className="admin-menu-toggle" type="button" aria-controls="admin-nav" aria-expanded={isMenuOpen} aria-label={isMenuOpen ? "Close admin menu" : "Open admin menu"} onClick={() => setIsMenuOpen((open) => !open)}>
            {isMenuOpen ? <FiX aria-hidden="true" /> : <FiMenu aria-hidden="true" />}
            <span>{isMenuOpen ? "Close" : "Menu"}</span>
          </button>
        </div>
        <nav className={`admin-nav${isMenuOpen ? " is-open" : ""}`} id="admin-nav" aria-label="Admin sections">
          <div className="admin-nav__group" role="group" aria-label="Overview"><p className="admin-sidebar__label">Overview</p><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin" end onClick={closeMenu}><FiGrid aria-hidden="true" /><span>Dashboard</span></NavLink></div>
          <div className="admin-nav__group" role="group" aria-label="Catalog"><p className="admin-sidebar__label">Catalog</p><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/products" onClick={closeMenu}><FiPackage aria-hidden="true" /><span>Products</span></NavLink><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/departments" onClick={closeMenu}><FiGrid aria-hidden="true" /><span>Departments</span></NavLink><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/media" onClick={closeMenu}><FiImage aria-hidden="true" /><span>Media Library</span></NavLink><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/inventory" onClick={closeMenu}><FiInbox aria-hidden="true" /><span>Inventory</span></NavLink></div>
          <div className="admin-nav__group" role="group" aria-label="Marketing"><p className="admin-sidebar__label">Marketing</p><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/collections" onClick={closeMenu}><FiLayers aria-hidden="true" /><span>Collections</span></NavLink><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/banners" onClick={closeMenu}><FiImage aria-hidden="true" /><span>Hero banners</span></NavLink><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/discounts" onClick={closeMenu}><FiTag aria-hidden="true" /><span>Discounts</span></NavLink></div>
          <div className="admin-nav__group" role="group" aria-label="Sales"><p className="admin-sidebar__label">Sales</p><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/orders" onClick={closeMenu}><FiShoppingBag aria-hidden="true" /><span>Orders</span></NavLink><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/customers" onClick={closeMenu}><FiUsers aria-hidden="true" /><span>Customers</span></NavLink><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/suppliers" onClick={closeMenu}><FiBriefcase aria-hidden="true" /><span>Suppliers</span></NavLink><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/analytics" onClick={closeMenu}><FiBarChart2 aria-hidden="true" /><span>Analytics</span></NavLink><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/shipping" onClick={closeMenu}><FiTruck aria-hidden="true" /><span>Shipping & tracking</span></NavLink></div>
          <div className="admin-nav__group" role="group" aria-label="Store"><p className="admin-sidebar__label">Store</p><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/settings" onClick={closeMenu}><FiSettings aria-hidden="true" /><span>Store settings</span></NavLink><NavLink className={({ isActive }) => `admin-nav__link${isActive ? " is-active" : ""}`} to="/admin/users" onClick={closeMenu}><FiUsers aria-hidden="true" /><span>Admin users</span></NavLink></div>
          <div className="admin-nav__group" role="group" aria-label="General"><Link className="admin-nav__link admin-mobile-store-link" to="/" onClick={closeMenu}><FiArrowLeft aria-hidden="true" /><span>Back to storefront</span><FiArrowUpRight aria-hidden="true" /></Link></div>
        </nav>
        <div className="admin-sidebar__bottom"><span className="admin-demo-indicator"><FiShield aria-hidden="true" /> Local preview: some sections are browser-local, not backend-synced</span><Link className="admin-store-link" to="/" onClick={closeMenu}><FiArrowLeft aria-hidden="true" /><span>Back to storefront</span><FiArrowUpRight aria-hidden="true" /></Link></div>
      </aside>
      <div className="admin-content">

        <header className="admin-topbar">
          <div>
            <p className="admin-eyebrow">KEMRA STORE ADMIN</p>
            <h1>Store overview</h1>
                  <p className="admin-topbar__description">A summary of your catalog, sales, stock, and store tools.</p>
          </div>
          <span className="admin-preview-badge"><FiClock aria-hidden="true" /> Admin workspace</span>
        </header>

        <section className="admin-stats" aria-label="Store summary">
          <MetricCard to="/admin/products" icon={<FiPackage aria-hidden="true" />} label="Published products" status={productSummary.status} value={productSummary.products.length} loading="Loading catalog" error="Catalog unavailable" note="Visible in your store" />
          <MetricCard to="/admin/orders" icon={<FiShoppingBag aria-hidden="true" />} label="New orders" status={orderSummary.status} value={newOrderCount} loading="Loading orders" error="Orders unavailable" note="Awaiting review" attention={newOrderCount > 0} />
          <MetricCard to="/admin/inventory" icon={<FiInbox aria-hidden="true" />} label="Low stock" status={productSummary.status} value={lowStockCount} loading="Loading stock" error="Stock unavailable" note={`1–${getLowStockThreshold()} available`} attention={lowStockCount > 0} />
          <MetricCard to="/admin/departments" icon={<FiGrid aria-hidden="true" />} label="Store sections" status={departmentSummary.status} value={mainDepartments.length} loading="Loading sections" error="Sections unavailable" note={`${childDepartmentCount} subcategories`} />
        </section>

        <section className="admin-activity-grid" aria-label="Recent activity and stock alerts">
          <div className="admin-activity-panel" aria-labelledby="admin-recent-orders-title">
            <div className="admin-panel-heading">
              <div><p className="admin-eyebrow">Sales</p><h2 id="admin-recent-orders-title">Recent orders</h2></div>
              <Link to="/admin/orders">All orders <FiArrowRight aria-hidden="true" /></Link>
            </div>
            {orderSummary.status === "loading" && <p className="admin-panel-message" role="status">Loading orders…</p>}
            {orderSummary.status === "error" && <p className="admin-panel-message is-error" role="alert">Orders could not be loaded.</p>}
            {orderSummary.status === "ready" && recentOrders.length === 0 && <p className="admin-panel-message">No orders have been placed yet.</p>}
            {orderSummary.status === "ready" && recentOrders.length > 0 && <ul className="admin-recent-orders">
              {recentOrders.map((order) => <li key={order.databaseId || order.id}>
                <div className="admin-order-primary"><strong>{order.id}</strong><span>{order.customer?.name || "Guest"}</span></div>
                <div className="admin-order-status"><span>{order.orderStatus}</span><small>{order.fulfillmentStatus}</small></div>
                <div className="admin-order-total"><strong>{Number(order.total || 0).toLocaleString("en-EG", { maximumFractionDigits: 2 })} {order.currencyCode || "EGP"}</strong><small>{formatShortDate(order.createdAt)}</small></div>
              </li>)}
            </ul>}
          </div>

          <div className="admin-activity-panel" aria-labelledby="admin-stock-alerts-title">
            <div className="admin-panel-heading">
              <div><p className="admin-eyebrow">Inventory</p><h2 id="admin-stock-alerts-title">Stock alerts</h2></div>
              <Link to="/admin/inventory">Manage stock <FiArrowRight aria-hidden="true" /></Link>
            </div>
            {productSummary.status === "loading" && <p className="admin-panel-message" role="status">Checking stock…</p>}
            {productSummary.status === "error" && <p className="admin-panel-message is-error" role="alert">Inventory summary could not be loaded.</p>}
            {productSummary.status === "ready" && stockAlerts.length === 0 && <p className="admin-panel-message">No low or out-of-stock products right now.</p>}
            {productSummary.status === "ready" && stockAlerts.length > 0 && <ul className="admin-stock-alerts">
              {stockAlerts.map((product) => <li key={product.id}>
                <div><strong>{product.title || "Untitled product"}</strong><small>{product.categoryName || "Uncategorized"}</small></div>
                <span className={isProductOutOfStock(product) ? "is-out" : "is-low"}>{isProductOutOfStock(product) ? "Out of stock" : "Low stock"}</span>
              </li>)}
            </ul>}
          </div>
        </section>

        <section className="admin-management" aria-labelledby="admin-management-title">
          <div className="admin-section-heading">
            <div>
              <p className="admin-eyebrow">Quick access</p>
              <h2 id="admin-management-title">Manage your store</h2>
            </div>
            <span className="admin-section-note">Every admin workspace in one place</span>
          </div>
          <div className="admin-tool-grid">
            {dashboardSections
              .filter((section) => {
                const needed = sectionPermissions[section.title];
                return !needed || authRoles.includes("Owner") || authPermissions.includes(needed);
              })
              .map((section) => (
              <Link className="admin-tool-card" to={section.to} key={section.title} onClick={closeMenu}>
                <span className="admin-tool-card__icon">{section.icon}</span>
                <span className={`admin-tool-card__status${section.status !== "Server managed" ? " is-preview" : ""}`}>
                  {section.status}
                </span>
                <h3>{section.title}</h3>
                <p>{section.description}</p>
                <span className="admin-tool-card__link">Open {section.title.toLowerCase()} <FiArrowRight aria-hidden="true" /></span>
              </Link>
            ))}
          </div>
        </section>

        <section className="admin-categories" aria-labelledby="admin-categories-title">
          <div className="admin-section-heading">
            <div>
              <p className="admin-eyebrow">Catalog structure</p>
              <h2 id="admin-categories-title">Your store sections</h2>
            </div>
            <Link className="admin-section-action" to="/admin/departments">Manage sections <FiArrowRight aria-hidden="true" /></Link>
          </div>
          {departmentSummary.status === "loading" && <p className="admin-section-message" role="status">Loading departments…</p>}
          {departmentSummary.status === "error" && <p className="admin-section-message is-error" role="alert">Departments could not be loaded. Open Departments to retry.</p>}
          {departmentSummary.status === "ready" && mainDepartments.length === 0 && <p className="admin-section-message">No sections yet. Create your first section to organize the storefront.</p>}
          {departmentSummary.status === "ready" && mainDepartments.length > 0 && <div className="admin-category-list">
            {mainDepartments.map((department) => {
              const children = departmentSummary.departments.filter((item) => item.parentId === department.id);
              return <Link className="admin-category-row" to="/admin/departments" key={department.id}>
                <span className="admin-category-row__title">{department.name}</span>
                <small>{children.length ? `${children.length} subcategories` : "No subcategories yet"}{department.isComingSoon ? " · Coming soon" : department.isVisible ? " · Visible" : " · Hidden"}</small>
                {children.length > 0 && <span className="admin-category-row__children">{children.map((child) => child.name).join(" · ")}</span>}
              </Link>;
            })}
          </div>}
        </section>

        <p className="admin-disclaimer" role="note">
          Customer directory, analytics, and shipping are derived from the latest 200 server orders; customer accounts, carriers, and tracking are not available yet. Existing catalog, inventory, and order workspaces continue to use their current data sources.
        </p>
      </div>
    </div>
  );
}

function MetricCard({ to, icon, label, status, value, loading, error, note, attention = false }) {
  const displayValue = status === "ready" ? (value ?? 0) : "—";
  const detail = status === "loading" ? loading : status === "error" ? error : note;
  return (
    <Link className={`admin-stat-card${attention ? " is-attention" : ""}`} to={to}>
      <span className="admin-stat-card__icon">{icon}</span>
      <span className="admin-stat-card__label">{label}</span>
      <strong>{displayValue}</strong>
      <small>{detail}</small>
    </Link>
  );
}

function formatShortDate(value) {
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? "Date unavailable" : new Intl.DateTimeFormat("en-EG", { day: "numeric", month: "short" }).format(date);
}









export default AdminPage;
