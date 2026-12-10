import { useEffect, useMemo, useState } from "react";
import { FiSearch, FiUsers } from "react-icons/fi";
import { listAdminOrders } from "./adminOrders";
import { customerReport } from "./adminReports";
import { AdminPreviewWorkspace } from "./AdminPreviewWorkspace";
import { formatMoney } from "../../money";
import "./AdminPreviewPages.css";

export default function AdminCustomersPage() {
  const [orders, setOrders] = useState([]);
  const [query, setQuery] = useState("");
  const [segment, setSegment] = useState("All customers");
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    listAdminOrders({ signal: controller.signal })
      .then((loaded) => { if (!controller.signal.aborted) setOrders(loaded); })
      .catch((loadError) => { if (!controller.signal.aborted && loadError.name !== "AbortError") setError(loadError.message || "Customers could not be loaded."); })
      .finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, []);

  const report = useMemo(() => customerReport(orders), [orders]);
  const customers = useMemo(() => report.customers.filter((customer) => {
    const matchesSegment = segment === "All customers" || customer.segment === segment;
    const needle = query.trim().toLowerCase();
    const matchesQuery = [customer.name, customer.email, customer.phone].some((value) => String(value || "").toLowerCase().includes(needle));
    return matchesSegment && matchesQuery;
  }), [report.customers, query, segment]);

  const now = new Date();
  const currentMonth = now.getMonth();
  const currentYear = now.getFullYear();
  const newThisMonth = report.customers.filter((customer) => {
    if (!customer.firstOrderAt) return false;
    const firstOrder = new Date(customer.firstOrderAt);
    return !Number.isNaN(firstOrder.getTime()) && firstOrder.getMonth() === currentMonth && firstOrder.getFullYear() === currentYear;
  }).length;
  const currency = orders.find((order) => order.currencyCode)?.currencyCode || "EGP";

  return <AdminPreviewWorkspace eyebrow="Sales" title="Customers" description="Customer directory derived from the latest 200 real server order snapshots. Guest checkout is supported; no separate customer accounts or contact exports are implied.">
    {error && <p className="admin-preview-error" role="alert">{error}</p>}
    {loading ? <p className="admin-preview-empty" role="status">Loading customers from orders.</p> : <>
      <section className="admin-preview-metrics" aria-label="Customer summary">
        <article className="admin-preview-metric"><span>Total customers</span><strong>{report.totalCustomers}</strong><small>Derived from current order history</small></article>
        <article className="admin-preview-metric"><span>New this month</span><strong>{newThisMonth}</strong><small>First recorded order this month</small></article>
        <article className="admin-preview-metric"><span>Returning customers</span><strong>{report.returningRate.toFixed(1)}%</strong><small>More than one order</small></article>
        <article className="admin-preview-metric"><span>Average recorded value</span><strong>{formatMoney(report.averageLifetimeSpend, currency)}</strong><small>Per customer; cancelled orders excluded</small></article>
      </section>
      <section className="admin-preview-panel" aria-labelledby="admin-customers-title">
        <header className="admin-preview-panel__head"><div><h2 id="admin-customers-title">Customer directory</h2><p>Contact snapshot + order history from Orders</p></div>
          <label className="admin-preview-search"><FiSearch aria-hidden="true" /><span className="admin-visually-hidden">Search customers</span><input type="search" value={query} onChange={(event) => setQuery(event.target.value)} placeholder="Search name, email, or phone" /></label>
        </header>
        <div className="admin-preview-filters" role="group" aria-label="Filter customer segment">{["All customers", "New", "Returning"].map((item) => <button key={item} type="button" className={segment === item ? "is-active" : ""} onClick={() => setSegment(item)}>{item}</button>)}</div>
        {customers.length ? <div className="admin-preview-table-wrap"><table className="admin-preview-table"><thead><tr><th>Customer</th><th>Phone</th><th>Orders</th><th>Recorded value</th><th>Last order</th><th>Segment</th></tr></thead><tbody>
          {customers.map((customer) => <tr key={customer.key}><td><strong>{customer.name}</strong><small>{customer.email}</small></td><td>{customer.phone || "—"}</td><td>{customer.orders}</td><td><strong>{formatMoney(customer.spent, currency)}</strong></td><td>{customer.latest ? new Date(customer.latest).toLocaleString() : "—"}</td><td><span className={`admin-preview-tag${customer.segment === "New" ? " is-cool" : ""}`}>{customer.segment}</span></td></tr>)}
        </tbody></table></div> : <div className="admin-preview-empty"><FiUsers aria-hidden="true" /><p>No recorded customers match this search.</p></div>}
        <footer className="admin-preview-table-foot">Showing {customers.length} of {report.totalCustomers} customers · customer accounts are optional; guest orders are included.</footer>
      </section>
    </>}
  </AdminPreviewWorkspace>;
}
