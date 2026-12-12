import { Link, NavLink } from "react-router-dom";
import { FiArrowLeft, FiBarChart2, FiClock, FiShoppingBag, FiTruck, FiUsers } from "react-icons/fi";

const links = [
  { to: "/admin/orders", label: "Orders", icon: <FiShoppingBag aria-hidden="true" /> },
  { to: "/admin/customers", label: "Customers", icon: <FiUsers aria-hidden="true" /> },
  { to: "/admin/analytics", label: "Analytics", icon: <FiBarChart2 aria-hidden="true" /> },
  { to: "/admin/shipping", label: "Shipping", icon: <FiTruck aria-hidden="true" /> },
];

export function AdminPreviewWorkspace({ eyebrow, title, description, stateLabel, notice, children }) {
  return (
    <div className="admin-preview-page">
      <div className="admin-preview-wrap">
        <Link className="admin-preview-back" to="/admin"><FiArrowLeft aria-hidden="true" /> Dashboard overview</Link>
        <header className="admin-preview-heading">
          <div><p className="admin-preview-eyebrow">{eyebrow}</p><h1>{title}</h1><p>{description}</p></div>
          <span className="admin-preview-state"><FiClock aria-hidden="true" /> {stateLabel || "Derived from latest 200 server orders"}</span>
        </header>
        <nav className="admin-preview-nav" aria-label="Sales workspaces">
          {links.map((item) => <NavLink key={item.to} to={item.to} className={({ isActive }) => `admin-preview-nav__link${isActive ? " is-active" : ""}`}>
            {item.icon}<span>{item.label}</span>
          </NavLink>)}
        </nav>
        <p className="admin-preview-notice" role="note">{notice || "Figures and records here are derived from the latest 200 server orders. Customer accounts, carriers, and shipment tracking are not available yet."}</p>
        {children}
      </div>
    </div>
  );
}
