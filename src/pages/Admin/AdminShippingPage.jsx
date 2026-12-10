import { useEffect, useMemo, useState } from "react";
import { FiSearch, FiTruck } from "react-icons/fi";
import { listAdminOrders, updateAdminOrder } from "./adminOrders";
import { shippingReport } from "./adminReports";
import { AdminPreviewWorkspace } from "./AdminPreviewWorkspace";
import "./AdminPreviewPages.css";

const filters = ["All", "Unfulfilled", "Preparing", "Shipped", "Delivered"];
const nextFulfillment = {
  Unfulfilled: "Preparing",
  Preparing: "Shipped",
  Shipped: "Delivered",
};
const nextLabel = {
  Unfulfilled: "Mark preparing",
  Preparing: "Mark shipped",
  Shipped: "Mark delivered",
};

export default function AdminShippingPage() {
  const [orders, setOrders] = useState([]);
  const [filter, setFilter] = useState("All");
  const [query, setQuery] = useState("");
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [updatingId, setUpdatingId] = useState("");

  async function refresh() {
    const loaded = await listAdminOrders();
    setOrders(loaded);
  }

  useEffect(() => {
    const controller = new AbortController();
    listAdminOrders({ signal: controller.signal })
      .then((loaded) => { if (!controller.signal.aborted) setOrders(loaded); })
      .catch((loadError) => { if (!controller.signal.aborted && loadError.name !== "AbortError") setError(loadError.message || "Shipments could not be loaded."); })
      .finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, []);

  const report = useMemo(() => shippingReport(orders), [orders]);
  const shipments = useMemo(() => report.shipments.filter((shipment) => {
    const matchesStatus = filter === "All" || shipment.state === filter;
    const needle = query.trim().toLowerCase();
    const matchesQuery = [shipment.order, shipment.customer].some((value) => String(value || "").toLowerCase().includes(needle));
    return matchesStatus && matchesQuery;
  }), [report.shipments, filter, query]);

  async function advance(shipment) {
    const nextState = nextFulfillment[shipment.state];
    if (!nextState || updatingId) return;
    setError("");
    setUpdatingId(shipment.order);
    try {
      await updateAdminOrder(shipment.source, { fulfillmentStatus: nextState, reason: "Shipping board update", note: null });
      await refresh();
    } catch (updateError) {
      setError(updateError.message || "Shipment could not be updated. Reload and retry.");
    } finally {
      setUpdatingId("");
    }
  }

  return <AdminPreviewWorkspace eyebrow="Fulfillment" title="Shipping & tracking" description="Fulfillment board backed by the latest 200 real server orders. Carrier pickup, tracking numbers, shipment events and customer notifications are not tracked; no external shipping provider is invented.">
    {error && <p role="alert">{error}</p>}
    {loading ? <p className="admin-preview-empty" role="status">Loading shipments.</p> : <>
      <section className="admin-preview-metrics" aria-label="Shipping summary">
        <article className="admin-preview-metric"><span>To fulfill</span><strong>{report.unfulfilled}</strong><small>Orders awaiting packing</small></article>
        <article className="admin-preview-metric"><span>Preparing</span><strong>{report.preparing}</strong><small>Actual server orders</small></article>
        <article className="admin-preview-metric"><span>Shipped</span><strong>{report.shipped}</strong><small>Awaiting delivery confirmation</small></article>
        <article className="admin-preview-metric"><span>Delivered</span><strong>{report.delivered}</strong><small>Confirmed delivered</small></article>
      </section>
      <section className="admin-preview-panel" aria-labelledby="shipments-title">
        <header className="admin-preview-panel__head"><div><h2 id="shipments-title">Shipment board</h2><p>Real order status · server version checks + inventory movements</p></div>
          <label className="admin-preview-search"><FiSearch aria-hidden="true" /><span className="admin-visually-hidden">Search shipments</span><input type="search" value={query} onChange={(event) => setQuery(event.target.value)} placeholder="Search order or customer" /></label>
        </header>
        <div className="admin-preview-filters" role="group" aria-label="Filter shipments">{filters.map((item) => <button key={item} type="button" className={filter === item ? "is-active" : ""} onClick={() => setFilter(item)}>{item}</button>)}</div>
        {shipments.length ? <div className="admin-shipping-list">{shipments.map((shipment) => <article className="admin-shipment" key={shipment.order}>
          <div className="admin-shipment__order"><strong>{shipment.order}</strong><small>{shipment.customer}</small><span className={`admin-preview-tag${shipment.state === "Delivered" ? "" : " is-warm"}`}>{shipment.state}</span></div>
          <div className="admin-shipment__carrier"><strong>Carrier / tracking not tracked</strong><small>Last order update: {shipment.updated ? new Date(shipment.updated).toLocaleString() : "Unknown"}</small></div>
          <div className="admin-shipment__tracking"><span>Tracking number</span><code>Not recorded</code>{nextFulfillment[shipment.state] && <button type="button" disabled={Boolean(updatingId)} onClick={() => advance(shipment)}>{updatingId === shipment.order ? "Updating…" : nextLabel[shipment.state]}</button>}</div>
        </article>)}</div> : <div className="admin-preview-empty"><FiTruck aria-hidden="true" /><p>No shipments match this filter.</p></div>}
      </section>
    </>}
  </AdminPreviewWorkspace>;
}
