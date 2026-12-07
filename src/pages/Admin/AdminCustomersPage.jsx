import { useMemo, useState } from "react";
import { FiSearch, FiUsers } from "react-icons/fi";
import { AdminPreviewWorkspace } from "./AdminPreviewWorkspace";
import "./AdminPreviewPages.css";

const sampleCustomers = [
  { name: "Mariam Hassan", email: "mariam@example.com", phone: "+20 10 0000 1201", orders: 4, spent: 4280, latest: "Dec 06, 2026", segment: "Returning" },
  { name: "Omar Adel", email: "omar@example.com", phone: "+20 11 0000 2402", orders: 2, spent: 1860, latest: "Dec 05, 2026", segment: "Returning" },
  { name: "Nour Samir", email: "nour@example.com", phone: "+20 12 0000 3603", orders: 1, spent: 740, latest: "Dec 04, 2026", segment: "New" },
  { name: "Youssef Ali", email: "youssef@example.com", phone: "+20 10 0000 4804", orders: 1, spent: 1290, latest: "Dec 02, 2026", segment: "New" },
  { name: "Salma Nabil", email: "salma@example.com", phone: "+20 15 0000 5205", orders: 3, spent: 3160, latest: "Nov 29, 2026", segment: "Returning" },
];

const money = (value) => `${value.toLocaleString("en-EG")} EGP`;

export default function AdminCustomersPage() {
  const [query, setQuery] = useState("");
  const [segment, setSegment] = useState("All customers");
  const customers = useMemo(() => sampleCustomers.filter((customer) => {
    const matchesSegment = segment === "All customers" || customer.segment === segment;
    const matchesQuery = [customer.name, customer.email, customer.phone].some((value) => value.toLowerCase().includes(query.trim().toLowerCase()));
    return matchesSegment && matchesQuery;
  }), [query, segment]);

  return <AdminPreviewWorkspace eyebrow="Sales" title="Customers" description="A customer directory brings contact details and purchase history together, whether shoppers check out as guests or sign in.">
    <section className="admin-preview-metrics" aria-label="Customer summary">
      <article className="admin-preview-metric"><span>Total customers</span><strong>248</strong><small>Illustrative overview</small></article>
      <article className="admin-preview-metric"><span>New this month</span><strong>36</strong><small>First recorded purchase</small></article>
      <article className="admin-preview-metric"><span>Returning customers</span><strong>31%</strong><small>More than one order</small></article>
      <article className="admin-preview-metric"><span>Average lifetime spend</span><strong>2,140</strong><small>EGP per customer</small></article>
    </section>
    <section className="admin-preview-panel" aria-labelledby="admin-customers-title">
      <header className="admin-preview-panel__head"><div><h2 id="admin-customers-title">Customer directory</h2><p>Contact information and order history in one place</p></div>
        <label className="admin-preview-search"><FiSearch aria-hidden="true" /><span className="admin-visually-hidden">Search customers</span><input type="search" value={query} onChange={(event) => setQuery(event.target.value)} placeholder="Search name, email, or phone" /></label>
      </header>
      <div className="admin-preview-filters" role="group" aria-label="Filter customer segment">{["All customers", "New", "Returning"].map((item) => <button key={item} type="button" className={segment === item ? "is-active" : ""} onClick={() => setSegment(item)}>{item}</button>)}</div>
      {customers.length ? <div className="admin-preview-table-wrap"><table className="admin-preview-table"><thead><tr><th>Customer</th><th>Phone</th><th>Orders</th><th>Total spent</th><th>Last order</th><th>Segment</th></tr></thead><tbody>
        {customers.map((customer) => <tr key={customer.email}><td><strong>{customer.name}</strong><small>{customer.email}</small></td><td>{customer.phone}</td><td>{customer.orders}</td><td><strong>{money(customer.spent)}</strong></td><td>{customer.latest}</td><td><span className={`admin-preview-tag${customer.segment === "New" ? " is-cool" : ""}`}>{customer.segment}</span></td></tr>)}
      </tbody></table></div> : <div className="admin-preview-empty"><FiUsers aria-hidden="true" /><p>No sample customers match this search.</p></div>}
      <footer className="admin-preview-table-foot">Showing {customers.length} illustrative profiles · Customer accounts are optional; guest orders can belong in this directory too.</footer>
    </section>
  </AdminPreviewWorkspace>;
}
