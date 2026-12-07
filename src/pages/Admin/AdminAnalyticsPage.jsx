import { FiArrowDownRight, FiArrowUpRight } from "react-icons/fi";
import { AdminPreviewWorkspace } from "./AdminPreviewWorkspace";
import "./AdminPreviewPages.css";

const weeklySales = [
  { day: "Mon", amount: 38 }, { day: "Tue", amount: 54 }, { day: "Wed", amount: 45 },
  { day: "Thu", amount: 72 }, { day: "Fri", amount: 62 }, { day: "Sat", amount: 92 }, { day: "Sun", amount: 68 },
];
const topProducts = [
  ["J'adore Eau de Parfum", "Fragrance", "42", "EGP 6,300"],
  ["Classic Runner", "Sneakers", "28", "EGP 5,040"],
  ["Everyday Watch", "Watches", "19", "EGP 4,560"],
  ["Soft Musk 50 ml", "Fragrance", "17", "EGP 2,550"],
];

export default function AdminAnalyticsPage() {
  return <AdminPreviewWorkspace eyebrow="Reports" title="Analytics" description="A standard store overview puts revenue, orders, customer behavior, and best-selling products in one readable place.">
    <section className="admin-preview-metrics" aria-label="Analytics summary">
      <article className="admin-preview-metric"><span>Gross sales</span><strong>EGP 84,260</strong><small><FiArrowUpRight aria-hidden="true" /> +12.4% vs previous period</small></article>
      <article className="admin-preview-metric"><span>Orders</span><strong>126</strong><small><FiArrowUpRight aria-hidden="true" /> +8.1% vs previous period</small></article>
      <article className="admin-preview-metric"><span>Average order value</span><strong>EGP 668</strong><small><FiArrowUpRight aria-hidden="true" /> +3.7% vs previous period</small></article>
      <article className="admin-preview-metric"><span>Returning customer rate</span><strong>31%</strong><small><FiArrowDownRight aria-hidden="true" /> −1.2% vs previous period</small></article>
    </section>
    <div className="admin-analytics-grid">
      <section className="admin-preview-panel" aria-labelledby="sales-chart-title">
        <header className="admin-preview-panel__head"><div><h2 id="sales-chart-title">Sales over time</h2><p>Illustrative daily totals · current week</p></div><span className="admin-preview-tag is-muted">Gross sales · EGP</span></header>
        <div className="admin-analytics-chart" role="img" aria-label="Illustrative weekly sales bar chart, highest on Saturday">
          {weeklySales.map((item) => <div className="admin-analytics-bar" key={item.day}><div className="admin-analytics-bar__track"><span className="admin-analytics-bar__fill" style={{ "--bar-height": `${item.amount}%` }} /></div><span>{item.day}</span></div>)}
        </div>
      </section>
      <section className="admin-preview-panel" aria-labelledby="sales-breakdown-title">
        <header className="admin-preview-panel__head"><div><h2 id="sales-breakdown-title">Sales breakdown</h2><p>Example report cards</p></div></header>
        <ul className="admin-analytics-list"><li><span>Products</span><strong>EGP 78,400</strong></li><li><span>Discounts</span><strong>− EGP 2,140</strong></li><li><span>Shipping</span><strong>EGP 8,000</strong></li><li><span>Refunds</span><strong>− EGP 0</strong></li><li><span>Net sales</span><strong>EGP 84,260</strong></li></ul>
      </section>
    </div>
    <section className="admin-preview-panel admin-analytics-products" aria-labelledby="top-products-title">
      <header className="admin-preview-panel__head"><div><h2 id="top-products-title">Top products</h2><p>Ranked by units sold in this sample period</p></div></header>
      <div className="admin-preview-table-wrap"><table className="admin-preview-table"><thead><tr><th>Product</th><th>Department</th><th>Units sold</th><th>Gross sales</th></tr></thead><tbody>{topProducts.map(([name, category, units, sales]) => <tr key={name}><td><strong>{name}</strong></td><td>{category}</td><td>{units}</td><td><strong>{sales}</strong></td></tr>)}</tbody></table></div>
    </section>
  </AdminPreviewWorkspace>;
}
