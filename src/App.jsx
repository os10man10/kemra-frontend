import { lazy, Suspense, useEffect, useLayoutEffect, useRef, useState } from "react";
import { FaArrowUp, FaCheck } from "react-icons/fa6";
import BtmHeader from "./components/header/BtmHeader";
import TopHeader from "./components/header/TopHeader";
import { matchPath, Outlet, Route, Routes, useLocation, useNavigationType } from "react-router-dom";
import { AuthProvider } from "./auth/AuthContext";
import { useAuth } from "./auth/useAuth";
import RequireOwner, { RequirePermission, RequireRole } from "./auth/RequireOwner";
import AdminSessionBar from "./components/admin/AdminSessionBar";

import AuthPage from "./pages/AuthPage";
import Home from "./pages/Home/Home";
import CartPage from "./pages/CartPage";
import CheckoutPage from "./pages/CheckoutPage";
import FavoritesPage from "./pages/FavoritesPage";
import ProductDetails from "./pages/productDetails/productDetails";
import SearchResults from "./pages/SearchResults";
import CategoryPage from "./pages/CategoryPage";
import CollectionPage from "./pages/CollectionPage";
import NotFoundPage from "./pages/NotFoundPage";
import AboutPage from "./pages/AboutPage";
import ContactPage from "./pages/ContactPage";
const AdminPage = lazy(() => import("./pages/Admin/AdminPage"));
const AdminProductsPage = lazy(() => import("./pages/Admin/AdminProductsWorkspace"));
const AdminInventoryPage = lazy(() => import("./pages/Admin/AdminInventoryPage"));
const AdminBannersPage = lazy(() => import("./pages/Admin/AdminBannersPage"));
const AdminCollectionsPage = lazy(() => import("./pages/Admin/AdminCollectionsPage"));
const AdminStoreSettingsPage = lazy(() => import("./pages/Admin/AdminStoreSettingsPage"));
const AdminDiscountsPage = lazy(() => import("./pages/Admin/AdminDiscountsPage"));
const AdminOrdersPage = lazy(() => import("./pages/Admin/AdminOrdersPage"));
const AdminCustomersPage = lazy(() => import("./pages/Admin/AdminCustomersPage"));
const AdminSuppliersPage = lazy(() => import("./pages/Admin/AdminSuppliersPage"));
const AdminAnalyticsPage = lazy(() => import("./pages/Admin/AdminAnalyticsPage"));
const AdminShippingPage = lazy(() => import("./pages/Admin/AdminShippingPage"));
const AdminMediaPage = lazy(() => import("./pages/Admin/AdminMediaPage"));
const AdminDepartmentsPage = lazy(() => import("./pages/Admin/AdminDepartmentsPage"));
const AdminUsersPage = lazy(() => import("./pages/Admin/AdminUsersPage"));
import SiteFooter from "./components/SiteFooter";
import { CartProvider, useCart } from "./context/CartContext";
import { FavoritesProvider } from "./FavoritesContext";
import { RatingProvider } from "./RatingContext";

function CartToast() {
  const { notification, storageError } = useCart();
  const [dismissedNotificationId, setDismissedNotificationId] = useState(null);

  useEffect(() => {
    if (!notification) return undefined;
    const timeoutId = window.setTimeout(() => setDismissedNotificationId(notification.id), 2600);
    return () => window.clearTimeout(timeoutId);
  }, [notification]);

  const showNotification = notification && notification.id !== dismissedNotificationId;
  if (!showNotification && !storageError) return null;

  return (
    <>
      {storageError && (
        <div className="cart-toast cart-toast-error" role="alert" aria-live="assertive">
          <span className="cart-toast-check">!</span>
          <span><strong>Storage warning</strong><small>{storageError}</small></span>
        </div>
      )}
      {showNotification && (
        <div className="cart-toast" role="status" aria-live="polite">
          <span className="cart-toast-check">{notification.type === "limit" ? "!" : <FaCheck />}</span>
          <span>
            <strong>{notification.type === "limit" ? "Stock limit reached" : "Added to cart"}</strong>
            <small>{notification.productTitle}</small>
          </span>
        </div>
      )}
    </>
  );
}

function BackToTopButton() {
  const [isVisible, setIsVisible] = useState(false);

  useEffect(() => {
    const updateVisibility = () => setIsVisible(window.scrollY > 420);
    updateVisibility();
    window.addEventListener("scroll", updateVisibility, { passive: true });
    return () => window.removeEventListener("scroll", updateVisibility);
  }, []);

  const scrollToTop = () => {
    const reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    window.scrollTo({ top: 0, left: 0, behavior: reducedMotion ? "instant" : "smooth" });
  };

  return (
    <button
      className={`back-to-top${isVisible ? " is-visible" : ""}`}
      type="button"
      onClick={scrollToTop}
      aria-label="Back to top"
      title="Back to top"
      tabIndex={isVisible ? 0 : -1}
      aria-hidden={!isVisible}
    >
      <FaArrowUp aria-hidden="true" />
    </button>
  );
}

function ScrollToTop() {
  const { pathname, hash } = useLocation();
  const navigationType = useNavigationType();

  useLayoutEffect(() => {
    if (navigationType === "POP") return undefined;

    if (hash) {
      let secondFrame = 0;
      const firstFrame = window.requestAnimationFrame(() => {
        secondFrame = window.requestAnimationFrame(() => {
          const target = document.getElementById(hash.slice(1));
          if (!target) {
            window.scrollTo({ top: 0, left: 0, behavior: "instant" });
            return;
          }

          const headerHeight = document.querySelector(".site-header")?.getBoundingClientRect().height || 0;
          const targetTop = target.getBoundingClientRect().top + window.scrollY - headerHeight - 12;
          window.scrollTo({ top: targetTop, left: 0, behavior: "smooth" });
        });
      });

      return () => {
        window.cancelAnimationFrame(firstFrame);
        window.cancelAnimationFrame(secondFrame);
      };
    }

    window.scrollTo({ top: 0, left: 0, behavior: "instant" });
    return undefined;
  }, [pathname, hash, navigationType]);

  return null;
}

/** All /admin routes share one Owner-guard layout; public routes stay unchanged. */

function AppShell() {
  const location = useLocation();
  // React Router matching is case-insensitive; matchPath keeps layout styling aligned.
  const isAdminRoute = matchPath("/admin/*", location.pathname) !== null;
  const { status } = useAuth();
  const headerRef = useRef(null);
  const mainRef = useRef(null);

  useLayoutEffect(() => {
    const header = headerRef.current;
    const main = mainRef.current;
    if (!main) return undefined;

    const syncMainOffset = () => {
      main.style.paddingTop = header
        ? `${Math.ceil(header.getBoundingClientRect().height)}px`
        : "0px";
    };

    syncMainOffset();
    const resizeObserver = header ? new ResizeObserver(syncMainOffset) : null;
    resizeObserver?.observe(header);
    window.addEventListener("resize", syncMainOffset);

    return () => {
      resizeObserver?.disconnect();
      window.removeEventListener("resize", syncMainOffset);
      main.style.paddingTop = "";
    };
  }, [isAdminRoute]);

  return (
    <CartProvider>
      <FavoritesProvider>
        <RatingProvider>
          <>
            <ScrollToTop />
            {!isAdminRoute && (
              <>
                <header className="site-header" ref={headerRef}>
                  <TopHeader />
                  <BtmHeader />
                </header>
                <CartToast />
                <BackToTopButton />
              </>
            )}
            <main className={isAdminRoute ? "admin-app-main" : undefined} ref={mainRef}>
              {isAdminRoute && status === "authenticated" && <AdminSessionBar />}
              <Suspense fallback={<p className="route-loading" role="status">Loading pageâ€¦</p>}>
                <Routes>
                  <Route path="/" element={<Home />} />
                  <Route
                    path="/admin"
                    element={<RequireOwner><Outlet /></RequireOwner>}
                  >
                    <Route index element={<AdminPage />} />
                    <Route path="products" element={<RequirePermission permission="catalog.read"><AdminProductsPage /></RequirePermission>} />
                    <Route path="inventory" element={<RequirePermission permission="catalog.read"><AdminInventoryPage /></RequirePermission>} />
                    <Route path="banners" element={<RequirePermission permission="banners.read"><AdminBannersPage /></RequirePermission>} />
                    <Route path="collections" element={<RequirePermission permission="catalog.read"><AdminCollectionsPage /></RequirePermission>} />
                    <Route path="settings" element={<RequirePermission permission="settings.read"><AdminStoreSettingsPage /></RequirePermission>} />
                    <Route path="discounts" element={<RequirePermission permission="discounts.read"><AdminDiscountsPage /></RequirePermission>} />
                    <Route path="orders" element={<RequirePermission permission="orders.read"><AdminOrdersPage /></RequirePermission>} />
                    <Route path="customers" element={<RequirePermission permission="customers.read"><AdminCustomersPage /></RequirePermission>} />
                    <Route path="suppliers" element={<RequirePermission permission="suppliers.read"><AdminSuppliersPage /></RequirePermission>} />
                    <Route path="analytics" element={<RequirePermission permission="orders.read"><AdminAnalyticsPage /></RequirePermission>} />
                    <Route path="shipping" element={<RequirePermission permission="orders.read"><AdminShippingPage /></RequirePermission>} />
                    <Route path="media" element={<RequirePermission permission="media.read"><AdminMediaPage /></RequirePermission>} />
                    <Route path="departments" element={<RequirePermission permission="catalog.read"><AdminDepartmentsPage /></RequirePermission>} />
                    <Route path="users" element={<RequireRole role="Owner"><AdminUsersPage /></RequireRole>} />
                    <Route path="*" element={<NotFoundPage />} />
                  </Route>
                  <Route path="/login" element={<AuthPage />} />
                  <Route path="/cart" element={<CartPage />} />
                  <Route path="/checkout" element={<CheckoutPage />} />
                  <Route path="/favorites" element={<FavoritesPage />} />
                  <Route path="/about" element={<AboutPage />} />
                  <Route path="/contact" element={<ContactPage />} />
                  <Route path="/search" element={<SearchResults />} />
                  <Route path="/category/:category" element={<CategoryPage />} />
                  <Route path="/collection/:slug" element={<CollectionPage />} />
                  <Route path="/products/:id" element={<ProductDetails />} />
                  <Route path="*" element={<NotFoundPage />} />
                </Routes>
              </Suspense>
            </main>
            {!isAdminRoute && <SiteFooter />}
          </>
        </RatingProvider>
      </FavoritesProvider>
    </CartProvider>
  );
}

function App() {
  return (
    <AuthProvider>
      <AppShell />
    </AuthProvider>
  );
}

export default App;
