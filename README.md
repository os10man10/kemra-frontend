# Kemra storefront

Kemra is a React and Vite storefront for perfume, sneaker, and watch collections. The repository includes `backend/Kemra.Api`, an ASP.NET Core 10 API backed by EF Core + SQL Server. Product/catalog, checkout/orders, inventory, discounts, admin catalog/media/inventory/orders, and store settings use Kemra APIs; external payment, shipping, notifications, customer accounts, and real-time providers are not implemented. No connection string, secret, Owner account, or production domain is stored in this repository.

## Documentation

- [AGENTS.md](AGENTS.md) — agent/contributor instructions and authority order (read first).
- [docs/KEMRA_MASTER_ERP_ROADMAP.md](docs/KEMRA_MASTER_ERP_ROADMAP.md) — central ERP roadmap: target architecture, phases 0–15, and the decision register.
- [docs/BACKEND_DATA_MODEL.md](docs/BACKEND_DATA_MODEL.md) — detailed backend data model (tables, constraints, indexes).
- [docs/BACKEND_ROADMAP.md](docs/BACKEND_ROADMAP.md) — backend implementation history and evidence record (supporting documentation under the Master Roadmap above).
- [docs/ADMIN_SHOPIFY_ROADMAP.md](docs/ADMIN_SHOPIFY_ROADMAP.md) — admin panel supporting technical/historical reference (under the Master Roadmap above).
- [backend/README.md](backend/README.md) and [backend/Kemra.Api/README.md](backend/Kemra.Api/README.md) — backend run/test details.
- [project-management/README.md](project-management/README.md) and [project-management/TRACKER.md](project-management/TRACKER.md) — operational task tracker adopted under Master Roadmap §7.5 (subordinate to the Master Roadmap above; task registration does not imply implementation or verification).

## Run locally

```sh
npm install
npm run dev
```

## Project checks

```sh
npm run lint
npm run build
node scripts/check-session-state.mjs
```

Production builds require `VITE_API_BASE_URL`, set to an HTTPS KEMRA API origin. No production domain is invented. Backend checks use `dotnet build backend/Kemra.Api/Kemra.Api.csproj` and `dotnet run --project backend/Kemra.Api.Tests`; no database is required for non-SQL checks.

## Product data

Product requests are centralized in `src/services/products.js`. `VITE_API_BASE_URL` selects the Kemra.Api origin; local development can use the Vite proxy. No DummyJSON or mock catalog fallback exists.

**Cart + favorites:** browser `localStorage` stores only `productId`, `variantId`, `quantity`, `price`, and safe `thumbnail` recovery fields; products/images render from catalog. Legacy full-product/base64 records are strip-migrated. Favorites persistence is slim. Ratings remain a local preview. Cart storage quota failures are shown. Browser-stored customer data is not used for checkout.

**Checkout:** `POST /api/v1/orders` sends only ids, quantities, customer/order fields, payment method and `Idempotency-Key`. Server recomputes prices/discounts/totals, snapshots order lines/customer, verifies products/variants, reserves inventory, records movements/events, and applies supported discounts. Cash-on-delivery is the only current payment method. Shipping amount/tax are currently zero; shipping, refunds, external payment and notifications are not implemented. Client-side `unavailableItems`, totals and price display are convenience, not source of truth.

**Admin:** products/categories/collections/media/inventory/orders/discounts use Admin API. Store Settings uses `GET /api/v1/store-settings`, `GET/PUT /api/v1/admin/store-settings`. Customers/Analytics/Shipping derive from real server orders (currently bounded to the latest 200; no all-time claim). **Banners** use Admin/Public APIs on the expanded schema (`ExpandBannersForHeroContent`); legacy browser-local banners remain only as a failure fallback. Customer accounts, external shipping/carrier tracking, refunds, and external analytics are not implemented.

The contact form builds a `mailto:` link; it does not send a message directly from the site. Support email + http/https social + hero banner destinations are validated. Store Settings persistence requires the existing StoreSettings table in the deployed database; no migration is created here.
