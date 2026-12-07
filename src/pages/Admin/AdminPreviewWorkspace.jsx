import { Link, NavLink } from "react-router-dom";
import { FiArrowLeft, FiBarChart2, FiClock, FiShoppingBag, FiTruck, FiUsers } from "react-icons/fi";

const links = [
  { to: "/admin/orders", label: "Orders", icon: <FiShoppingBag aria-hidden="true" /> },
  { to: "/admin/customers", label: "Customers", icon: <FiUsers aria-hidden="true" /> },
  { to: "/admin/analytics", label: "Analytics", icon: <FiBarChart2 aria-hidden="true" /> },
  { to: "/admin/shipping", label: "Shipping", icon: <FiTruck aria-hidden="true" /> },
];

export function AdminPreviewWorkspace({ eyebrow, title, description, children }) {
  return (
    <div className="admin-preview-page">
      <div className="admin-preview-wrap">
        <Link className="admin-preview-back" to="/admin"><FiArrowLeft aria-hidden="true" /> Dashboard overview</Link>
        <header className="admin-preview-heading">
          <div><p className="admin-preview-eyebrow">{eyebrow}</p><h1>{title}</h1><p>{description}</p></div>
          <span className="admin-preview-state"><FiClock aria-hidden="true" /> Preview · not connected</span>
        </header>
        <nav className="admin-preview-nav" aria-label="Sales workspaces">
          {links.map((item) => <NavLink key={item.to} to={item.to} className={({ isActive }) => `admin-preview-nav__link${isActive ? " is-active" : ""}`}>
            {item.icon}<span>{item.label}</span>
          </NavLink>)}
        </nav>
        <p className="admin-preview-notice" role="note">Sample layout only. These figures and records are illustrative and are not saved or read from the store database.</p>
        {children}
      </div>
    </div>
  );
}
