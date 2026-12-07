import { useMemo, useState } from "react";
import { FiSearch, FiTruck } from "react-icons/fi";
import { AdminPreviewWorkspace } from "./AdminPreviewWorkspace";
import "./AdminPreviewPages.css";

const sampleShipments = [
  { order: "#KM-2048", customer: "Mariam Hassan", carrier: "Courier partner · example", tracking: "TRK-EX-2048", state: "Out for delivery", step: 3, updated: "Today, 10:20 AM" },
  { order: "#KM-2047", customer: "Omar Adel", carrier: "Courier partner · example", tracking: "TRK-EX-2047", state: "In transit", step: 2, updated: "Yesterday, 6:40 PM" },
  { order: "#KM-2046", customer: "Nour Samir", carrier: "Awaiting fulfillment", tracking: "Not assigned", state: "Preparing", step: 1, updated: "Dec 05, 2026" },
  { order: "#KM-2045", customer: "Salma Nabil", carrier: "Courier partner · example", tracking: "TRK-EX-2045", state: "Delivered", step: 4, updated: "Dec 04, 2026" },
];
const filters = ["All", "Preparing", "In transit", "Out for delivery", "Delivered"];

export default function AdminShippingPage() {
  const [filter, setFilter] = useState("All");
  const [query, setQuery] = useState("");
  const shipments = useMemo(() => sampleShipments.filter((shipment) => {
    const matchesStatus = filter === "All" || shipment.state === filter;
    const matchesQuery = [shipment.order, shipment.customer, shipment.tracking].some((value) => value.toLowerCase().includes(query.trim().toLowerCase()));
    return matchesStatus && matchesQuery;
  }), [filter, query]);

  return <AdminPreviewWorkspace eyebrow="Fulfillment" title="Shipping & tracking" description="Follow each order from preparation to delivery. Live carrier updates require a shipping provider integration, which can be connected in a later phase.">
    <section className="admin-preview-metrics" aria-label="Shipping summary">
      <article className="admin-preview-metric"><span>To fulfill</span><strong>8</strong><small>Orders awaiting packing</small></article>
      <article className="admin-preview-metric"><span>In transit</span><strong>12</strong><small>Illustrative shipment count</small></article>
      <article className="admin-preview-metric"><span>Out for delivery</span><strong>3</strong><small>With delivery partner</small></article>
      <article className="admin-preview-metric"><span>Delivered this month</span><strong>94</strong><small>Illustrative completed orders</small></article>
    </section>
    <section className="admin-preview-panel" aria-labelledby="shipments-title">
      <header className="admin-preview-panel__head"><div><h2 id="shipments-title">Shipment board</h2><p>Sample orders shown for layout review only</p></div>
        <label className="admin-preview-search"><FiSearch aria-hidden="true" /><span className="admin-visually-hidden">Search shipments</span><input type="search" value={query} onChange={(event) => setQuery(event.target.value)} placeholder="Search order or customer" /></label>
      </header>
      <div className="admin-preview-filters" role="group" aria-label="Filter shipments">{filters.map((item) => <button key={item} type="button" className={filter === item ? "is-active" : ""} onClick={() => setFilter(item)}>{item}</button>)}</div>
      {shipments.length ? <div className="admin-shipping-list">{shipments.map((shipment) => <article className="admin-shipment" key={shipment.order}>
        <div className="admin-shipment__order"><strong>{shipment.order}</strong><small>{shipment.customer}</small><span className={`admin-preview-tag${shipment.state === "Delivered" ? "" : " is-warm"}`}>{shipment.state}</span></div>
        <div className="admin-shipment__carrier"><strong>{shipment.carrier}</strong><small>Last update: {shipment.updated}</small><div className="admin-shipment__progress" aria-label={`${shipment.step} of 4 fulfillment steps complete`}>{[1,2,3,4].map((step) => <span key={step} className={step <= shipment.step ? "is-done" : ""} />)}</div></div>
        <div className="admin-shipment__tracking"><span>Tracking number</span><code>{shipment.tracking}</code></div>
      </article>)}</div> : <div className="admin-preview-empty"><FiTruck aria-hidden="true" /><p>No sample shipments match this filter.</p></div>}
      <p className="admin-shipping-footer">A production workflow typically records fulfillment status, carrier, tracking number, shipment date, delivery events, and customer notifications. No carrier lookup or order update is active in this preview.</p>
    </section>
  </AdminPreviewWorkspace>;
}
