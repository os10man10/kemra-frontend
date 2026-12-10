import { useEffect, useMemo, useState } from "react";
import { Link } from "react-router-dom";
import { FiArrowLeft, FiPackage, FiSearch, FiShoppingBag } from "react-icons/fi";
import {
  paymentStatuses,
  orderStatuses,
  fulfillmentStatuses,
  listAdminOrders,
  updateAdminOrder,
} from "./adminOrders";
import { formatMoney } from "../../money";
import "./AdminOrdersPage.css";

const filters = ["All", ...fulfillmentStatuses];

function formatDate(value) {
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? "Date unavailable" : new Intl.DateTimeFormat("en", { dateStyle: "medium", timeStyle: "short" }).format(date);
}

function AdminOrdersPage() {
  const [orders, setOrders] = useState([]);
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState("");
  const [savingOrderId, setSavingOrderId] = useState(null);
  const [activeFilter, setActiveFilter] = useState("All");
  const [search, setSearch] = useState("");
  const [notice, setNotice] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    listAdminOrders({ signal: controller.signal })
      .then((loaded) => { if (!controller.signal.aborted) setOrders(loaded); })
      .catch((error) => { if (!controller.signal.aborted) setLoadError(error.message || "Orders could not be loaded."); })
      .finally(() => { if (!controller.signal.aborted) setIsLoading(false); });
    return () => controller.abort();
  }, []);

  const visibleOrders = useMemo(() => {
    const query = search.trim().toLowerCase();
    return orders.filter((order) => {
      const matchesFilter = activeFilter === "All" || order.fulfillmentStatus === activeFilter;
      const matchesSearch = !query || [order.id, order.customer?.name, order.customer?.email, order.customer?.phone]
        .some((value) => String(value || "").toLowerCase().includes(query));
      return matchesFilter && matchesSearch;
    });
  }, [orders, activeFilter, search]);

  const changeOrder = async (order, changes, description) => {
    setNotice("");
    setSavingOrderId(order.id);
    try {
      const updated = await updateAdminOrder(order, changes);
      setOrders((current) => current.map((item) => item.id === order.id ? updated : item));
      setNotice(`Order ${order.id} ${description} saved.`);
    } catch (error) {
      setNotice(error.message || "The order could not be updated.");
    } finally {
      setSavingOrderId(null);
    }
  };

  return (
    <div className="admin-orders-page">
      <Link className="admin-orders-back" to="/admin"><FiArrowLeft aria-hidden="true" /> Admin overview</Link>
      <header className="admin-orders-heading">
        <div><p className="admin-eyebrow">Sales</p><h1>Orders</h1><p>Review store orders and update their progress.</p></div>
        <span className="admin-orders-count"><FiShoppingBag aria-hidden="true" /> {orders.length} orders</span>
      </header>

      <p className="admin-orders-note">Orders are saved to the store database. Cash on delivery is supported; shipping is confirmed separately and online payment or customer notifications are not connected.</p>
      {notice && <p className="admin-orders-feedback" role="status">{notice}</p>}

      <section className="admin-orders-panel" aria-labelledby="admin-orders-list-title">
        <div className="admin-orders-toolbar">
          <div><p className="admin-eyebrow">Store activity</p><h2 id="admin-orders-list-title">Order list</h2></div>
          <label className="admin-orders-search"><FiSearch aria-hidden="true" /><span className="admin-orders-visually-hidden">Search orders</span><input type="search" value={search} onChange={(event) => setSearch(event.target.value)} placeholder="Search order or customer" /></label>
        </div>
        <div className="admin-orders-filters" role="tablist" aria-label="Filter orders by status">
          {filters.map((filter) => (
            <button className={activeFilter === filter ? "is-active" : ""} key={filter} type="button" role="tab" aria-selected={activeFilter === filter} onClick={() => setActiveFilter(filter)}>
              {filter}<span>{filter === "All" ? orders.length : orders.filter((order) => order.fulfillmentStatus === filter).length}</span>
            </button>
          ))}
        </div>

        {loadError ? <div className="admin-orders-empty" role="alert"><strong>Orders could not be loaded</strong><span>{loadError}</span></div> : isLoading ? (
          <p className="admin-orders-empty" role="status">Loading orders…</p>
        ) : visibleOrders.length === 0 ? (
          <div className="admin-orders-empty"><FiPackage aria-hidden="true" /><strong>{orders.length ? "No matching orders" : "No orders yet"}</strong><span>{orders.length ? "Try another status or search term." : "Place an order through the storefront checkout to see it here."}</span></div>
        ) : (
          <div className="admin-orders-list">
            {visibleOrders.map((order) => (
              <article className="admin-order-card" key={order.id}>
                <div className="admin-order-card__top">
                  <div><strong>{order.id}</strong><span>{formatDate(order.createdAt)}</span></div>
                  <div className="admin-order-status-pills">
                    <span className={`admin-order-payment-status is-${String(order.paymentStatus || "Pending").toLowerCase()}`}>{order.paymentStatus}</span>
                    <span className={`admin-order-status is-${String(order.orderStatus || "New").toLowerCase()}`}>{order.orderStatus}</span>
                    <span className={`admin-order-status is-${String(order.fulfillmentStatus || "New").toLowerCase()}`}>{order.fulfillmentStatus}</span>
                  </div>
                </div>
                <div className="admin-order-card__details">
                  <div><small>Customer</small><strong>{order.customer?.name || "Guest"}</strong><span>{order.customer?.phone || order.customer?.email || "No contact details"}</span></div>
                  <div><small>Items</small><strong>{(order.items || []).reduce((sum, item) => sum + Number(item.quantity || 0), 0)} items</strong><span>{(order.items || []).map((item) => item.title).join(", ")}</span></div>
                  <div><small>Total</small><strong>{formatMoney(order.total, order.currencyCode)}</strong><span>{order.discountCode ? `${order.discountCode} applied` : "No discount"}</span></div>
                </div>
                <details className="admin-order-card__more">
                  <summary>View order details</summary>
                  <div className="admin-order-card__expanded">
                    <div className="admin-order-items">
                      {(order.items || []).map((item) => (
                        <div className="admin-order-item" key={item.cartKey || item.productId}>
                          <img src={item.thumbnail} alt="" />
                          <div><strong>{item.title}</strong><span>Qty: {item.quantity}{Object.entries(item.variants || {}).map(([key, value]) => ` · ${key}: ${value}`).join("")}</span></div>
                          <strong>{formatMoney(item.price * item.quantity, order.currencyCode)}</strong>
                        </div>
                      ))}
                    </div>
                    <dl className="admin-order-customer">
                      <div><dt>Email</dt><dd>{order.customer?.email || "—"}</dd></div>
                      <div><dt>Address</dt><dd>{[order.customer?.address, order.customer?.city, order.customer?.region].filter(Boolean).join(", ") || "—"}</dd></div>
                      <div><dt>Payment</dt><dd>{order.paymentStatus}</dd></div>
                      <div><dt>Order status</dt><dd>{order.orderStatus}</dd></div>
                      <div><dt>Fulfillment</dt><dd>{order.fulfillmentStatus}</dd></div>
                      <div><dt>Subtotal</dt><dd>{formatMoney(order.subtotal, order.currencyCode)}</dd></div>
                      {Number(order.discountAmount) > 0 && <div><dt>Discount</dt><dd>−{formatMoney(order.discountAmount, order.currencyCode)}</dd></div>}
                      <div><dt>Total</dt><dd>{formatMoney(order.total, order.currencyCode)}</dd></div>
                    </dl>
                  </div>
                </details>
                <div className="admin-order-status-controls">
                  <label className="admin-order-status-control"><span>Order</span><select disabled={savingOrderId === order.id} value={order.orderStatus} onChange={(event) => changeOrder(order, { orderStatus: event.target.value }, "order status")} aria-label={`Order status for ${order.id}`}>{orderStatuses.map((status) => <option key={status} value={status}>{status}</option>)}</select></label>
                  <label className="admin-order-status-control"><span>Payment</span><select disabled={savingOrderId === order.id || (order.paymentStatus !== "Paid" && order.fulfillmentStatus !== "Delivered")} value={order.paymentStatus} onChange={(event) => changeOrder(order, { paymentStatus: event.target.value }, "payment status")} aria-label={`Payment status for ${order.id}`}>{paymentStatuses.map((status) => <option key={status} value={status}>{status}</option>)}</select></label>
                  <label className="admin-order-status-control"><span>Fulfillment</span><select disabled={savingOrderId === order.id || order.orderStatus === "Cancelled"} value={order.fulfillmentStatus} onChange={(event) => changeOrder(order, { fulfillmentStatus: event.target.value }, "fulfillment status")} aria-label={`Fulfillment status for ${order.id}`}>{fulfillmentStatuses.map((status) => <option key={status} value={status}>{status}</option>)}</select></label>
                </div>
              </article>
            ))}
          </div>
        )}
      </section>
    </div>
  );
}

export default AdminOrdersPage;
