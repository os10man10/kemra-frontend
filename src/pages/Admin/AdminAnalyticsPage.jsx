import { useEffect, useMemo, useState } from "react";
import { listAdminOrders } from "./adminOrders";
import { analyticsReport } from "./adminReports";
import { AdminPreviewWorkspace } from "./AdminPreviewWorkspace";
import { formatMoney } from "../../money";
import "./AdminPreviewPages.css";

export default function AdminAnalyticsPage() {
  const [orders, setOrders] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    listAdminOrders({ signal: controller.signal })
      .then((loaded) => { if (!controller.signal.aborted) setOrders(loaded); })
      .catch((loadError) => { if (!controller.signal.aborted && loadError.name !== "AbortError") setError(loadError.message || "Analytics could not be loaded."); })
      .finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, []);

  const report = useMemo(() => analyticsReport(orders), [orders]);
  const currency = orders.find((order) => order.currencyCode)?.currencyCode || "EGP";
  const maxDailySales = Math.max(1, ...report.dailySales.map((day) => day.amount));

  return <AdminPreviewWorkspace eyebrow="Reports" title="Analytics" description="Reports derived only from the latest 200 real server order snapshots. No synthetic revenue, trends, refunds, customers or external analytics.">
    {error && <p role="alert">{error}</p>}
    {loading ? <p className="admin-preview-empty" role="status">Loading reports from server orders.</p> : report.orderCount === 0 && report.cancelledOrderCount === 0 ? <p className="admin-preview-empty">No server orders recorded yet.</p> : <>
      <section className="admin-preview-metrics" aria-label="Analytics summary">
        <article className="admin-preview-metric"><span>Gross sales</span><strong>{formatMoney(report.grossSales, currency)}</strong><small>Cancelled orders excluded</small></article>
        <article className="admin-preview-metric"><span>Orders</span><strong>{report.orderCount}</strong><small>{report.cancelledOrderCount} cancelled recorded</small></article>
        <article className="admin-preview-metric"><span>Average order value</span><strong>{formatMoney(report.averageOrderValue, currency)}</strong><small>Active recorded orders</small></article>
        <article className="admin-preview-metric"><span>Returning customer rate</span><strong>{report.returningCustomerRate.toFixed(1)}%</strong><small>More than one order</small></article>
      </section>
      <div className="admin-analytics-grid">
        <section className="admin-preview-panel" aria-labelledby="sales-chart-title">
          <header className="admin-preview-panel__head"><div><h2 id="sales-chart-title">Sales over time</h2><p>Actual daily totals · last 7 days</p></div><span className="admin-preview-tag is-muted">Gross sales · {currency}</span></header>
          <div className="admin-analytics-chart" role="img" aria-label="Daily sales bar chart for the last seven days">
            {report.dailySales.map((item) => <div className="admin-analytics-bar" key={item.key}><div className="admin-analytics-bar__track"><span className="admin-analytics-bar__fill" style={{ "--bar-height": `${(item.amount / maxDailySales) * 100}%` }} /></div><span>{item.day}</span></div>)}
          </div>
        </section>
        <section className="admin-preview-panel" aria-labelledby="sales-breakdown-title">
          <header className="admin-preview-panel__head"><div><h2 id="sales-breakdown-title">Sales breakdown</h2><p>Latest 200 server orders · active</p></div></header>
          <ul className="admin-analytics-list"><li><span>Products</span><strong>{formatMoney(report.breakdown.subtotal, currency)}</strong></li><li><span>Discounts</span><strong>− {formatMoney(report.breakdown.discounts, currency)}</strong></li><li><span>Shipping</span><strong>{formatMoney(report.breakdown.shipping, currency)}</strong></li><li><span>Tax</span><strong>{formatMoney(report.breakdown.tax, currency)}</strong></li><li><span>Net sales</span><strong>{formatMoney(report.breakdown.netSales, currency)}</strong></li></ul>
        </section>
      </div>
      <section className="admin-preview-panel admin-analytics-products" aria-labelledby="top-products-title">
        <header className="admin-preview-panel__head"><div><h2 id="top-products-title">Top products</h2><p>Ranked by units sold · recorded order lines</p></div></header>
        {report.topProducts.length ? <div className="admin-preview-table-wrap"><table className="admin-preview-table"><thead><tr><th>Product</th><th>Units sold</th><th>Gross sales</th></tr></thead><tbody>{report.topProducts.map((product) => <tr key={product.name}><td><strong>{product.name}</strong></td><td>{product.units}</td><td><strong>{formatMoney(product.sales, currency)}</strong></td></tr>)}</tbody></table></div> : <div className="admin-preview-empty">No product lines recorded.</div>}
      </section>
    </>}
  </AdminPreviewWorkspace>;
}
