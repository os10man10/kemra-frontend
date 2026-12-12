# KEMRA Master ERP Roadmap

**Document status:** Central long-term planning reference (documentation only — no implementation authorized by this document alone)
**Created:** 10 December 2026
**Architecture baseline:** Modular Monolith on C# / ASP.NET Core / SQL Server / Entity Framework Core
**Related documents:**

- Backend implementation history and evidence record (Supporting Technical Documentation): [BACKEND_ROADMAP.md](BACKEND_ROADMAP.md)
- Detailed data-model reference: [BACKEND_DATA_MODEL.md](BACKEND_DATA_MODEL.md)
- Admin-panel (Shopify-referenced) technical reference (Supporting Technical Documentation): [ADMIN_SHOPIFY_ROADMAP.md](ADMIN_SHOPIFY_ROADMAP.md)
- Backend READMEs: [../backend/README.md](../backend/README.md), [../backend/Kemra.Api/README.md](../backend/Kemra.Api/README.md)

> **Safety notice.** This document is a planning artifact. It does not authorize any code change, schema change, migration, seed, or database connection. `KemraDev` is the primary development database and must never be treated as disposable (see Section 9).

---

## 1. Purpose and How to Use This Document

KEMRA is being developed into a **complete, scalable Enterprise ERP system with Full Accounting**, covering the full business lifecycle: sales (e-commerce), procurement, inventory, logistics/shipping, payments, accounting and financial reporting, and administration.

This Master Roadmap is the **single authoritative long-term reference** for direction. It exists so that any future developer or AI coding agent can understand where the project is going, what is already built, what is only designed, and what remains undecided — without relying on old chat conversations.

**Rules of use:**

1. Before planning or implementing any phase, read this document and the detailed document it links to for that area.
2. `BACKEND_ROADMAP.md` remains the backend implementation history and evidence record; `BACKEND_DATA_MODEL.md` remains the detailed data-model reference. This Master Roadmap sets direction and dependencies; the detailed documents carry facts. If they conflict, Section 8 (Architecture Decision Register) states which decision is authoritative.
3. No phase may be marked complete on the basis of code generation alone. Completion requires tests and verification evidence (Section 11).
4. Future task tracking must reference the stable phase and epic IDs defined here (Section 7). No task files exist yet by design.
5. When an approved decision changes, update Section 8 and every impacted phase before implementation begins.

### 1.1 Reading guide: verified vs. proposed

Throughout this document:

- **Verified current implementation** = present in the repository (code and/or source migrations) at the time of writing.
- **Proposed target architecture** = approved direction that is *not yet implemented*. Presence in this roadmap never proves implementation.

## 2. Verified Current State (as of 10 December 2026)

Distinguished from the target architecture below. Database state was **not** inspected for this document; statements about applied migrations rely on repository documentation only.

**Verified implemented (repository evidence):**

- ASP.NET Core Web API (`net10.0`) with EF Core/SQL Server model of **37 tables in source** (27 original + 3 PH01 prep + 7 Batch 1 party tables; 16 source migrations with #16 present only as unapplied source — live-database counts remain exactly as recorded in §2B row 2a): catalog (11), inventory (2), orders (4), ASP.NET Core Identity admin tables (7), `Banners`, `StoreSettings`, `Discounts`, plus PH01 foundation-prep tables `AuditLogs`, `OutboxMessages`, `JournalSourceEvents` (prep only — no writers/workers yet); **15 source migrations** under `backend/Kemra.Api/Data/Migrations/` (13 tracked + working-tree `20261211084158_PH01FoundationPrep` and `20261211104709_AddAdminAccountLifecycle`). **Source Code State ≠ Live Database State**: files present in the working tree are not evidence of application to any live database (§2B row 2a remains Needs Verification). (`docs/BACKEND_DATA_MODEL.md`, `backend/Kemra.Api/Data/KemraDbContext.cs`)
- Catalog: categories (optional hierarchy), collections, products, option groups/values, variants with fingerprint uniqueness, media assets (bytes outside SQL Server), publication states.
- Inventory: single-location `OnHand`/`Reserved` balances with `Reserved` reserved at order acceptance, released on cancellation, converted on shipment; movement ledger with before/after values; conditional/`RowVersion` concurrency protections verified (scoped) on test databases.
- Orders: **guest checkout, Cash on Delivery only**. Server-side pricing, discount, totals; idempotency key + canonical request hash with race replay; order/payment/fulfillment statuses are separate; order events recorded; all monetary amounts `decimal(18,2)` with snapshot line items and customer snapshot.
- Discounts: order-level percentage/fixed codes, validity dates (inclusive end day, store-local), minimum subtotal, atomic **global** usage consumption and exactly-once restoration on cancellation. Per-customer limits, product/collection eligibility, and advanced types are **not** implemented.
- Admin identity: private Owner-only administration (cookie + CSRF, lockout, rate limiting, per-request security-stamp/Owner revalidation, production first-Owner provisioning command — present in the working tree at the time of writing but **not yet committed**). No public admin registration.
- Store settings (singleton row), banners (admin/public APIs), media upload, health/readiness endpoints, security headers, production host/data-protection guards.
- Admin screens derive Customers/Analytics/Shipping views from the latest 200 orders; there is **no all-time reporting** and no real carrier/tracking integration.

**Verified NOT implemented (absence confirmed in code):**

- No customer accounts, customer addresses, or guest-order linking.
- No electronic payment gateway, manual-transfer proof workflow, payment attempts/transactions ledger, webhooks, or refunds. Checkout accepts only `cash-on-delivery`; shipping and tax amounts are currently zero.
- No shipping carriers, quotes, shipments, or tracking events.
- No notifications, outbox, or background job processing.
- No procurement/suppliers, no multi-warehouse inventory, no accounting/general ledger, no financial statements.

**Known documentation conflicts to track (not silently resolved):** older sections state varying migration counts and `KemraDev` application states. Section 8.3 records these; the authoritative rule is to re-read live migration history before any separately authorized database operation.

### 2A. Official Phase Numbering and Cross-Document Mapping

**The phase numbering in this Master Roadmap (Phases 0–15, Section 5) is the only official numbering for KEMRA.** Numbers in older documents are retained there as historical references only and must not be read as the same scope — equal numbers do **not** imply equal scope. All new references (tasks, commits, evidence) use Master phases.

| Master phase (official) | Official name | Older equivalents (historical naming only) | Mapping note |
|---|---|---|---|
| 0 | Architecture, Requirements & Target Data Model | Backend old Phase 0 (scope/decisions) + parts of old Phase 2 (schema design); PDF plan Phase 0 (baseline/preview) | Partial overlap; old Phase 0 was narrower |
| 1 | Database Foundation & Data Integrity | Backend old Phase 2 (SQL Server/EF Core schema) | Closest match; Master adds collation/currency/RowVersion completion |
| 2 | Identity, Roles, Permissions & Security | Backend old Phase 3 (admin login); Admin Shopify Phase 9 (frontend access/security items) | Partial overlap from two documents |
| 3 | Customers & Customer Account Management | Admin Shopify Phase 6 (Customers); Backend old Phase 7 guest-checkout note | No Backend old phase owns customer accounts |
| 4 | Catalog & Product Management | Backend old Phases 4–5; Admin Shopify Phase 1 (products) + Phase 5 (content, partial); PDF Phases 1–2 | Split across three old schemes |
| 5 | Multi-Warehouse Inventory | Backend old Phase 6 (single-warehouse inventory/concurrency); Admin Shopify Phase 2 (inventory screen) | Old phases implemented the single-warehouse subset only |
| 6 | Orders & Order Lifecycle | Backend old Phase 7 (Checkout/Orders) + Phase 8 (admin panel, orders part); Admin Shopify Phase 3 | Closest match; terminal-state policy still open (ADR-O7) |
| 7 | Multi-Provider Payments & Financial Transactions | Backend old Phase 10 (notifications/payments/shipping combined); PDF Phase 5 (payments part) | Old Phase 10 bundled three Master phases (7, 8, 13 notifications part) |
| 8 | Multi-Carrier Shipping & Logistics | Backend old Phase 10 (combined, see above); PDF Phase 5 (shipping part) | No dedicated old phase |
| 9 | Discounts, Campaigns & Marketing | Backend old Phase 9 (discounts/content/settings); Admin Shopify Phase 4 (discount expansion); PDF Phase 5 (discounts part) | Old Backend Phase 9 also covered banners/settings (now Catalog scope) |
| 10 | Procurement & Supplier Management | — | **No equivalent in any older document** |
| 11 | Full Accounting & General Ledger | — | **No equivalent**; Backend old Phase 9 tax-adjacent wording is not accounting |
| 12 | Financial Reports & Business Intelligence | Backend old Phase 11 (performance/security/hosting, reporting fragments); Admin Shopify Phase 7 (overview/reports) | Partial overlap from two documents |
| 13 | Audit, Notifications, Outbox & Background Processing | Backend old Phase 10 (notifications part only) | Audit/Outbox/Jobs had no old phase |
| 14 | External Integrations | Backend old Phase 10 (provider integrations part); PDF Phase 5 (provider parts) | Partial overlap |
| 15 | Comprehensive Testing, Security, Performance & Production Readiness | Backend old Phase 11 (performance/security/hosting/launch); Admin Shopify Phase 9 (pre-launch access/security); PDF Phase 7 (security & launch) | Split across three old schemes |

The dated PDF plan (`output/pdf/Kemra_Project_Completion_Plan_2026-12-04.pdf`, ignored local artifact) is a **historical record of the state on 2026-12-04**; several items it lists as not implemented (operational orders/checkout/inventory) have since been implemented in the COD guest slice. It is not a planning reference.

### 2B. Current Project Status — Verified Implementation

This section is the **single reference for current implementation status**. It was reconciled against code, tests, and documents in the repository (Stage 3 discovery). Statuses use only: **Done — Verified** · **Partially Done** · **In Progress** · **Not Started** · **Blocked** · **Needs Verification**. Per row: *Implemented* = code exists; *Verified* = tests/evidence scope; frontend integration and live operation are stated separately where relevant. **Row 2a is the sole exception**: it records authorized read-only live inspections (2026-12-11, updated after approved application); every other row describes source state only, and live status beyond row 2a remains unverified. Percentages are intentionally not shown: no inventoried task list with weights exists yet (Section 7 defines weights for the future), so counts by status are given instead — inventing percentages would mislead.

| # | Module / Feature (Master phase) | Status | Implemented scope | Verified scope / Evidence | Remaining work | Dependencies / Blockers |
|---|---|---|---|---|---|---|
| 1 | Architecture & Target Data Model (P0) | **Partially Done** | This roadmap, decision register, `docs/BACKEND_DATA_MODEL.md` for the implemented slice | Document review (Stage 3 discovery); no code/tests applicable | Extended target model (customers/payments/shipping/procurement/accounting) still design-level only; audit/outbox prep tables exist in source but audit writers/outbox workers remain design-level only (§2B #18) | ADR-O items (Section 8.2) |
| 2 | Database foundation & integrity (P1) | **Partially Done** | 37-table EF model (27 + PH01 prep tables + 7 Batch 1 party tables) with composite FKs, filtered uniques, CHECKs, `RowVersion` on Product/Inventory/Order/Banner/Category/Collection/Variant/Discount/StoreSettings/Customer/CustomerContact/CustomerAddress/ContactChallenge/Supplier plus prep tables `OutboxMessages`/`JournalSourceEvents` (`backend/Kemra.Api/Data/KemraDbContext.cs`, `20261211084158_PH01FoundationPrep`, `20261212104727_AddBatch1PartyMasterData`); 16 source migrations in `Data/Migrations/` (migration #16 is source-only, generated without DB connection, not applied to any database). Source Code State only — see row 2a for Live Database State | Model/endpoint checks in `backend/Kemra.Api.Tests` (56 files); scoped SQL concurrency evidence recorded for C-01/C-02/H-01 on test DBs; Batch A disposable drill executed 2026-12-11 on `Kemra_Phase1_Disposable_20261210_PH01A001` (LocalDB `KEMRA-P1-Verify`, DB_ID 13): all 15 migrations applied by the suite and 7/7 SQL lifecycle/audit/rollback checks passed — that database is now preserved evidence and is not reusable for suite reruns without fresh approved provisioning; KemraDev itself since migrated to 15 under separate approval (row 2a). **Live-database applied state: verified for KemraDev (row 2a)** | Collation + format CHECKs; integer-piasters (BIGINT) storage for NEW monetary entities per ADR-O16 (historical `decimal(18,2)` columns retained, not auto-converted) | **ADR-O11 (exact collation verification)** blocks PH01 schema freeze; ADR-O16 decided 2026-12-10 for new money |
| 2a | Live Database Migration State (P1) | **Done — Verified** | 16 source migration files exist in the working tree — 13 tracked through the 2026-12-11 merge plus `20261211084158_PH01FoundationPrep`, `20261211104709_AddAdminAccountLifecycle`, and Batch 1 `20261212104727_AddBatch1PartyMasterData` (source-only, generated without DB contact, **not applied** to any database) (`backend/Kemra.Api/Data/Migrations/`). This is **Source Code State only** and is not evidence of application to any live database | Authorized read-only live inspection 2026-12-11 (sqlcmd `-K ReadOnly`, SELECT-only in rolled-back transactions): KemraDev ONLINE (compat 160, SQL 16.0.1230.4); `__EFMigrationsHistory` shows 15 migrations applied (ProductVersion 10.0.15), last applied `20261211104709_AddAdminAccountLifecycle` (#14/#15 applied 2026-12-11 under separate explicit approval with backup gate) | Re-verify history after any future approved apply | Explicit owner approval for any database inspection; ADR-O11/O16 for future changes |
| 3 | Admin identity — Owner authentication (P2) | **Done — Verified** | Cookie + CSRF + lockout + rate limits + per-request stamp/Owner revalidation (`KemraApi.cs`, `Endpoints/AuthEndpoints.cs`, `AdminOwnerSessionValidator.cs`); frontend login via `src/services/auth.js` | Auth/session/rate-limit checks in test harness | — (within Owner-only scope) | — |
| 4 | Production first-Owner provisioning CLI (P2) | **In Progress** | `--provision-owner-production` in working tree (uncommitted): environment/target gates, `sp_getapplock`, shared `AddKemraDatabase`/`ConfigureKemraIdentity` (`AdminOwnerProvisioning.cs`, `Program.cs`) | Gate/parsing checks added (`OwnerProvisioningChecks.cs`); documented mirror-harness R1/R2 evidence. **Real CLI production-path success: NOT RUN** — not Done | Commit (owner decision), real-CLI TTY drill, password-reset command (separate approval) | Owner approval; TTY runbook |
| 5 | Fine-grained RBAC / permissions (P2) | **Partially Done** | Updated 2026-12-11 (working tree, commit pending): 16-permission read/write catalog (`AdminPermissions.cs`; customers/suppliers read/write added by Batch 1, 2026-12-12), deny-by-default permission policies with Owner bypass (`AdminAuthorization.cs`, `KemraApi.cs`), read/write policy assignment per admin group (`Endpoints/AdminEndpointGroups.cs`), Owner-only admin lifecycle endpoints for create/list/disable/enable/roles/permission-grants (`Endpoints/AdminUsersEndpoints.cs`, `AdminAccountLifecycle.cs`), admin `IsEnabled` lifecycle columns (`20261211104709_AddAdminAccountLifecycle`) | RBAC/permission-matrix and lifecycle checks executed 2026-12-11 (Batch A): `admin-auth-endpoints`, `admin-owner-session`, `admin-permission-matrix`, `admin-kemra-http-e2e` suites passed; Session/Logout opened to authenticated admins and Admin Users UI added in the same batch. PH02 completion implemented in source 2026-12-12: additive session roles/permissions with frontend permission guards/navigation filtering, Owner-initiated employee password reset (stamp rotation + audit; no employee self-service), login/logout audit (fail-closed), and banner/media/store-settings audit writers. Step-up triggers/mechanism and ADR-O14 lockout-DoS enhancement remain owner decisions; SQL-backed verification completed 2026-12-12: ph02-sql — 10 passed, 0 failed, 0 skipped, on authorized disposable database KemraPH02Verification_20261212 (DB_ID 13). Database retained; test fixtures cleaned. No live database was touched. **Formal PH02 closure recorded 2026-12-12: PH02 — IMPLEMENTED WITH EXPLICIT DEFERRED GATES** (independent read-only audit completed; based on previously captured implementation-pass evidence — build 0 errors, party-model 12/12, party-endpoints 16/16, admin-auth-endpoints 29/29, frontend 81/81 + build PASS, session-state PASS, lint 8 pre-existing — not re-executed for closure). Deferred gates remain open: category/collection audit completion (Phase 13), step-up policy and ADR-O14 (owner decisions), ADR-O10 retention, customer authentication/recovery (Batch 6/ADR-O17), D9 evidence/BIN2 implementation, production runtime servicing (UNKNOWN). PH02 changes remain uncommitted in the working tree; this closure record claims no commit or push | Commit of the Batch A slice and migration #15 application (separate owner approvals); no session/frontend gaps remain in Batch A scope | Phase 1 (done in source) |
| 6 | Customers & guest linking (P3) | **Partially Done** | Batch 1 implemented in source 2026-12-12: `Customers`/`CustomerContacts`/`CustomerAddresses` masters, `ContactChallenges` (VerifyContact only, four-eyes), nullable `Orders.CustomerId`, customers admin API + backend-backed Customers page (`Endpoints/CustomersEndpoints.cs`, `src/services/adminCustomers.js`). Guest-order linking execution deferred (consent assurance); `GuestOrderLinks` not created | Source-level evidence: migration source `20261212104727_AddBatch1PartyMasterData` generated without DB connection (not applied anywhere); `party-model`/`party-endpoints` no-DB suites; dedicated `party-sql` executed **11/11 PASS** on the isolated disposable DB `KemraBatch1Verification_20261212` (all 16 migrations applied there only, 2026-12-12; five previously blocked scenarios passed complete downstream assertions after two test-only harness corrections). **Formal Batch 1 source-implementation closure recorded 2026-12-12** (review verdict READY WITH EXPLICIT DEFERRED GATES, based on previously captured evidence — build 0 errors, no-DB suites, frontend 80/80, disposable `party-sql` 11/11 — not re-executed for closure). Closure covers source implementation only; D9 evidence/BIN2 implementation, concurrency and audit-failure proof, and any live migration remain open deferred gates. Live DB state UNKNOWN | Guest-order linking with automated customer-facing consent, customer authentication (ADR-O17), retention/tiering (ADR-O10) | ADR-O17 (auth method), ADR-O10 (retention), ADR-O11 (collation, D9 gate) |
| 7 | Catalog foundation (P4) | **Done — Verified** | Categories/collections/products/options/variants/media/banners APIs (`Endpoints/CatalogEndpoints.cs`, `AdminCatalogEndpoints.cs`, `BannerEndpoints.cs`, `MediaEndpoints.cs`); storefront consumes them (`src/services/products.js`, `adminProducts.js`, `adminBanners.js`) | Catalog model/endpoint checks; frontend tests (18 files, 71 tests passing; count updated 2026-12-12) | — (legacy local fallback retired 2026-12-12; API failure shows no hero) | — |
| 8 | Catalog completion enhancements (P4) | **Partially Done** | Option-group reconciliation, media lifecycle, search/filter/pagination exist to a degree | Scoped checks only; historical completion items in old Backend Phases 4–5 not all closed | Remaining completion items per `BACKEND_ROADMAP.md` | Phase 1 (currency/concurrency) |
| 9 | Single-warehouse inventory operations (P5 base) | **Done — Verified** | `Inventory`/`InventoryMovements`, reservation at order acceptance, release on cancel, conversion on ship, adjustments (`Endpoints/AdminCatalogEndpoints.cs`, `CatalogEndpoints.cs`) | H-01 SQL scenarios and C-02 checkout-race evidence recorded on test DBs (scoped) | — (within single-warehouse scope) | — |
| 10 | Multi-warehouse inventory & valuation (P5) | **Not Started** | No warehouse dimension anywhere in Models | — | Warehouses, counts, transfers, explicit reservations, valuation | Phase 1; valuation policy under ADR-O13 |
| 11 | Orders & guest COD checkout (P6) | **Partially Done** | Guest COD checkout, server pricing/discount, idempotency + request-hash replay, snapshots, `OrderEvents`, admin status PATCH with ETag (`Endpoints/CatalogEndpoints.cs`, `AdminCatalogEndpoints.cs`); frontend checkout consumes it | Checkout/order/inventory concurrency checks (scoped SQL evidence) | Terminal-state policy, admin pagination beyond latest 200, customer/payment/shipping references; RequestHash keying (unkeyed SHA-256 vs keyed HMAC, key custody/rotation, legacy verification) remains open (ADR-O19) | **ADR-O7** blocks vocabulary migration; Phase 3 for customer ref; ADR-O19 for RequestHash hardening |
| 12 | Payments — gateways, manual, COD ledger, refunds, webhooks (P7) | **Not Started** | None — only `Orders.PaymentStatus` string; sole accepted method is COD | — | Entire module (Section 4) | **Blocked for implementation: ADR-O1, ADR-O3, ADR-O4**; O8/O9 for refunds/webhooks detail |
| 13 | Shipping — carriers, quotes, shipments (P8) | **Not Started** | None — `ShippingAmount` is hardcoded 0 at checkout | — | Entire module (Section 4) | **Blocked for implementation: ADR-O2, ADR-O5, ADR-O12** |
| 14 | Discounts (P9) | **Partially Done** | Order-level codes, validity/minimum, server calculation, atomic **global** usage + exactly-once restoration (transactional `ExecuteUpdate`) | Discount model/SQL usage groups A/B/C recorded on test DB (scoped) | Per-customer limits, product/collection eligibility, max amount, stacking policy, usage ledger, validation rate limiting | Phase 3 identity; ADR-O4 for refund paths |
| 15 | Procurement & suppliers (P10) | **Partially Done** | Supplier master only (Batch 1, 2026-12-12): `Suppliers`/`SupplierContacts`/`SupplierAddresses`, manual normalized-unique `Code`, suppliers admin API + page (`Endpoints/SuppliersEndpoints.cs`, `src/services/adminSuppliers.js`). Procurement documents remain entirely unimplemented | Source-level evidence as row 6 (same migration source; no-DB suites; dedicated `party-sql` 11/11 PASS on the same disposable DB, supplier cases included). **Batch 1 source-implementation closure recorded 2026-12-12 — see row 6** (source only; procurement documents remain entirely deferred) | Requisitions, purchase orders, goods receipts, supplier invoices/returns, AP | Phases 2, 5 |
| 16 | Full Accounting & GL (P11) | **Not Started** | **Design only** (Section 4) — zero accounting code/entities; design is not implementation | — | Entire module (Section 4, Phase 11) | **Blocked for implementation: ADR-O13, ADR-O6** |
| 17 | Financial reports & BI (P12) | **Partially Done** | Admin analytics derived live from orders (latest 200) in frontend (`src/pages/Admin/AdminReports*`, `tests/admin-reports.test.mjs`) | Frontend report checks | All-time server aggregation, financial statements | Phase 11 for statements |
| 18 | Audit / Notifications / Outbox / Jobs (P13) | **Partially Done** | Updated 2026-12-11 (prep only, working tree): `AuditLogs`, `OutboxMessages`, and `JournalSourceEvents` tables/model/migration exist (`KemraDbContext.cs`, `20261211084158_PH01FoundationPrep`) with idempotency/sequence/polling indexes; **audit writers implemented 2026-12-11 (fail-closed, transactional) for the six lifecycle events; no outbox producers, workers, notifications, or retention enforcement exist yet**; precursors `OrderEvents` (still without actor) and `InventoryMovements` unchanged | Model checks for the three prep tables present in `backend/Kemra.Api.Tests/FoundationPrepModelChecks.cs` (working tree) | Outbox producers/consumers + hosted workers (Phase 13), notifications, retention enforcement; lifecycle audit atomicity proven on a disposable SQL database (2026-12-11 drill, PH01A001) | ADR-O10 (retention), ADR-O15 (channels) |
| 19 | External integrations (P14) | **Not Started** | No payment/carrier/notification provider integrations | — | Per-provider adapters + certification | ADR-O1, O2, O15; Phase 13 |
| 20 | Media storage (local) (P14 part) | **Partially Done** | Local file storage provider + upload/list/update/delete endpoints (`Media/MediaStorage.cs`, `Endpoints/MediaEndpoints.cs`); admin UI consumes it | Media upload validator checks | Durable provider + CDN decision (ADR-O18) | **ADR-O18 (new, open)** |
| 21 | Production readiness (P15) | **In Progress** | CI + CodeQL (`.github/workflows/`), security headers, production host/Data-Protection guards, hardening batches (historical record in `BACKEND_ROADMAP.md`) | CI definitions exist; no remote run claimed in repo evidence | Hosting/TLS/domain, backup+restore drills, load targets, key custody operations | External deployment decisions; live-DB state unverified |

**Status counts across the 22 inventoried features (no percentages — see above):** Done — Verified **4** (#2a, #3, #7, #9) · Partially Done **11** (#1, #2, #5, #6, #8, #11, #14, #15, #17, #18, #20) — updated 2026-12-12: #6 Customers and #15 Suppliers moved from Not Started to Partially Done based on Batch 1 source evidence (masters implemented; linking/procurement deferred) · In Progress **2** (#4, #21) · Not Started **5** (#10, #12, #13, #16, #19) · Blocked **0 as a standalone status** (blockers are recorded per row; #12/#13/#16 are Not Started *and* blocked for design/implementation as noted) · Needs Verification **0** (#2a verified 2026-12-11 by authorized read-only live inspection — see row).

## 3. Architecture Principles (Approved)

1. **Modular Monolith first.** Start with a well-structured modular monolith. Do not introduce microservices without a documented architectural justification and explicit approval. Modules communicate through clear service boundaries and owned tables; cross-module writes occur inside explicit transactions.
2. **Backend and database enforce critical rules.** Prices, discounts, totals, stock, payment states, and accounting balances are computed and enforced server-side and, where the database can express them, by constraints (unique, check, foreign keys, filtered indexes). The browser is never a source of truth.
3. **Integrity by design:** concurrency control (`RowVersion`/conditional updates), transactional boundaries, idempotency for retryable operations, and auditability of every consequential change.
4. **Snapshots for history.** Orders, payments, shipments, and journal entries preserve the values that were true at the time of the business event; later catalog/master-data changes do not rewrite history.
5. **Append-only financial and audit records.** Posted accounting entries, payment ledger entries, inventory movements, and audit logs are immutable; corrections use reversal/adjustment records.
6. **No invented business policy.** Tax, accounting, refund, shipping-pricing, and lifecycle policies that are not approved remain open decisions (Section 8.2) and must not be smuggled into code.
7. **Incremental delivery.** Modules are implemented phase by phase (Section 6) on top of the verified foundation; each phase has explicit acceptance criteria and rollback considerations.
8. **Bundles are deferred.** No bundle-specific tables, columns, relationships, or implementation tasks exist in the current target architecture. (See ADR-A12.)

### 3.1 Module map (target)

| Module | Owns (data responsibility) | Key boundaries |
|---|---|---|
| Identity & Access (Admin) | Admin users/roles/permissions | Fully separate from customer identity |
| Customers | Customer accounts, addresses, contact verification, guest-order links | Order customer snapshot remains the historical record copy |
| Catalog | Categories, collections, products, variants, media refs | Prices are store-currency amounts until a currency decision lands |
| Inventory | Balances per warehouse, movements, reservations, counts, transfers | Cart never reserves; reservation occurs at order acceptance |
| Orders | Order header/lines/snapshots/events, lifecycle | Financial truth lives in Payments/Accounting, not only in order status |
| Payments | Providers, attempts, manual proofs, ledger, webhooks, refunds | Credentials by secure reference only — never plaintext secrets |
| Shipping | Carriers/services, quotes, shipments, tracking events | Price snapshot fixed at order creation; multiple shipments per order |
| Discounts & Campaigns | Codes, eligibility, usage ledger, stacking policy | Server-side calculation only; atomic, idempotent consumption |
| Procurement | Suppliers, requisitions, purchase orders, receipts, supplier invoices/returns | Feeds Inventory and Accounts Payable |
| Accounting | Chart of accounts, journals, GL, AR/AP, periods, reconciliation, **expenses (Expense Management is owned by this module)** | Posted entries immutable and balanced; traceable to source events |
| Audit | Immutable audit log | Every linking, approval, and sensitive mutation recorded |
| Notifications / Outbox | Transactional outbox, deliveries, retries | External failures never lose or corrupt business transactions |
| Reporting / BI | Aggregation queries and financial statements | Read-only over operational + accounting data |

## 4. Target Data Model — Summary

The detailed model remains in `BACKEND_DATA_MODEL.md`; this section records the *target* shape so phases can be planned against it. New items below are **proposed**, not implemented.

- **Identity/Admin (existing):** seven `AspNet*` tables, `int` keys; the `Owner` role still exists, and fine-grained permissions now exist partially in the working tree (the Phase 2 extension, §2B #5 **Partially Done** — `/session` and `/logout` are open to any authenticated admin (bare authorization) and the Admin Users UI exists in the working tree), separate from customers. (Historical wording at original writing: single `Owner` role only.)
- **Customers (new):** `Customers` (normalized email/phone verified flags, status, `RowVersion`), `CustomerAddresses`, `CustomerContactVerifications` (proof of ownership), `GuestOrderLinks` (`OrderId` unique, method, linked-at/by) with mandatory audit. Guest orders link only after proof; matching email/phone alone is insufficient. Orders gain an optional `CustomerId` later; the customer snapshot stays. **Supersession note (Batch 1, 2026-12-12):** the implemented customer contact shape is the dedicated `CustomerContacts` table (multiple normalized email/phone contacts with per-contact verification) plus `CustomerAddresses` — see `BACKEND_DATA_MODEL.md` Batch 1 records; the inline email/phone description above is the pre-Batch-1 target summary. Stable `CustomerId` identity and immutable order snapshots are unchanged.
- **Catalog (existing, extensible):** current 11 tables; future currency columns on prices/discounts if multi-currency is approved; no bundle tables.
- **Inventory (extend):** current balances/movements gain warehouse dimension (`WarehouseId`, default warehouse) in Phase 5, plus explicit `InventoryReservations` when multi-shipment/partial allocation requires line-level reservation records, stock counts, and valuation fields feeding accounting. `Available = OnHand − Reserved` remains computed, never a second stored truth.
- **Orders (extend):** current header/lines/snapshots/events gain optional customer reference, payment-method/provider references, shipping quote/shipment references, and expanded status vocabularies via check-constraint migration **before** the corresponding code ships. Derived payment/fulfillment totals are reconciled against ledgers, not hand-edited.
- **Payments (new):** `PaymentProviders` (code, type `gateway|manual|cod`, enabled, **credential reference + key version** — never plaintext secrets); `Payments`; `PaymentAttempts` (unique attempt number, provider transaction ref); `ManualPaymentProofs` (wallet type incl. Vodafone Cash, Etisalat Cash, InstaPay; review status, reviewer, reason); `PaymentTransactions` append-only ledger (authorize/capture/void/refund/COD-collected, unique idempotency key); `WebhookEvents` (unique provider event id, payload hash, processing status/attempts); `Refunds` (partial/full, unique idempotency key, approvals). Rules: proof upload ≠ success; manual payments need admin approval; COD is Paid only when collection is recorded; electronic payment becomes Paid per verified capture/settlement rules; order status is never the sole financial truth. Collections may attach to a manual sales invoice (`SalesInvoiceId`) instead of an order.
- **Shipping (new):** `ShippingProviders/Carriers`, service areas/zones, `ShippingQuotes` (carrier, service, amount, currency, expiry, provider quote ref) with the chosen quote snapshotted onto the order; `Shipments` (multi per order, tracking number unique per carrier, status), `ShipmentEvents` (unique provider event id), returns/cancellation states. Supports both KEMRA internal pricing and direct carrier quotes; no single-carrier coupling.
- **Discounts (extend):** current code table gains currency, maximum discount amount, per-customer usage limit, stacking policy/group; eligibility tables `DiscountProducts`/`DiscountCollections`; append-style `DiscountUsages` ledger (`OrderId` unique, consumed/released states) as the auditable record, with the existing counter either derived or maintained atomically with reconciliation. Coupon validation is rate-limited; calculation is server-side; restoration is exactly-once.
- **Procurement (new):** `Suppliers`, `PurchaseRequisitions`, `PurchaseOrders` (+lines), `GoodsReceipts` (+lines, inventory posting), `SupplierInvoices`, `SupplierReturns`, approval workflow states — integrated with AP.
- **Accounting (new):** `Accounts` (chart of accounts), `JournalEntries` + `JournalEntryLines` (balanced, immutable once posted, reversal links), `FinancialPeriods` (close/reopen controls), subledger AR/AP balances for customers/suppliers, bank/payment reconciliation records, expense records. Payment ledger and GL are separate concepts linked by traceable references. Sales invoices cover both online-order sales and admin-created manual sales (cash, optionally without a registered customer; credit only to a registered customer) through the same `SalesInvoices` structure — no POS subsystem (owner decision 2026-12-11).
- **Audit / Notifications / Outbox (new; prep tables `AuditLogs`/`OutboxMessages`/`JournalSourceEvents` now exist in source — §2B #18 **Partially Done (prep only)**; the tables alone do not provide audit writers or outbox workers):** `AuditLogs` (actor, action, entity, before/after redacted JSON, reason, correlation id); `OutboxMessages` (aggregate, event type, payload, attempts, next retry, unique idempotency key); `NotificationDeliveries` (channel, template, status, provider message id). Background workers poll with leases and exponential backoff; poison messages dead-letter visibly.

## 5. Phase Overview and Recommended Sequence

Phases are ordered by dependency, not by convenience. Two principles drive the sequence: (a) **foundations before features** (audit/outbox *fields and tables* are prepared early even though full processing lands in Phase 13), and (b) **money before books** (payments and procurement must be stable before the general ledger posts against them; accounting *design* however begins early).

| Phase | Title | Depends on |
|---|---|---|
| 0 | Architecture, Requirements & Target Data Model | — (this document + decision closure) |
| 1 | Database Foundation & Data Integrity | 0 |
| 2 | Identity, Roles, Permissions & Security | 1 |
| 3 | Customers & Customer Account Management | 1, 2 |
| 4 | Catalog & Product Management (completion) | 1 |
| 5 | Multi-Warehouse Inventory | 1 (Phase 4 catalog completion is independent) |
| 6 | Orders & Order Lifecycle | 1 (core lifecycle); 3 for customer reference; 5 for multi-warehouse allocation |
| 7 | Multi-Provider Payments & Financial Transactions | 6 |
| 8 | Multi-Carrier Shipping & Logistics | 6 |
| 9 | Discounts, Campaigns & Marketing | 3 (per-customer identity), 6 (order consumption); 7 only for refund-path integration |
| 10 | Procurement & Supplier Management | 5 |
| 11 | Full Accounting & General Ledger | 7, 10 (design from Phase 0) |
| 12 | Financial Reports & Business Intelligence | 11 (operational reports may start after 6) |
| 13 | Audit, Notifications, Outbox & Background Processing (full) | 1 (foundation), 7, 8 for consumers |
| 14 | External Integrations | 7, 8, 13 |
| 15 | Comprehensive Testing, Security, Performance & Production Readiness | all |

Each phase below follows the same template: Purpose · Scope · Modules · Dependencies/Prerequisites · Deliverables · Data-model impact · Security & integrity · Required automated tests · Acceptance criteria · Risks & rollback · Definition of Done · Out of scope. Items marked *(prep)* are architectural preparation only, explicitly not implementation.

---

### Phase 0 — Architecture, Requirements, and Target Data Model

- **Purpose:** Freeze the target architecture and the detailed data model before further schema growth; close or explicitly defer every open decision.
- **Scope:** Confirm modular boundaries; finalize entity/relationship/constraint/index design for Customers, Payments, Shipping, expanded Discounts, Procurement, Accounting, Audit/Outbox; document state machines for order/payment/shipment/refund lifecycles; record decisions in Section 8.
- **Modules:** all (design only).
- **Dependencies/prerequisites:** verified inventory of current code and docs (Section 2); owner approval of this roadmap.
- **Deliverables:** approved target data model in `BACKEND_DATA_MODEL.md` (extended), decision register closure or explicit deferrals, migration *plan* (not migrations) per phase.
- **Data-model impact:** none applied; design only.
- **Security & integrity:** define credential-reference strategy, PII handling/retention questions, append-only enforcement options per ledger.
- **Required tests:** none (design phase); review checklist against `BACKEND_DATA_MODEL.md` constraints.
- **Acceptance criteria:** every entity in Section 4 has fields, keys, uniques, checks, indexes, delete behavior, and concurrency noted; open decisions classified block/not-block.
- **Risks & rollback:** risk of designing against unapproved policy — mitigated by Section 8.2. Rollback: revert documents only.
- **Definition of Done:** owner-approved design freeze; conflicts in older docs recorded in 8.3.
- **Out of scope:** any code or schema change; any task creation.

### Phase 1 — Database Foundation and Data Integrity

- **Purpose:** Strengthen the existing schema so future modules attach safely: integrity, concurrency, money/currency, and index foundations.
- **Scope:** `RowVersion` on entities lacking it (Category/Collection/Discount/StoreSettings/Variant as approved); database collation decision and code/slug format checks; currency columns or an approved single-currency freeze procedure (ADR-O16); order search/status indexes; totals invariants as check constraints where expressible; order status vocabulary *design* is a Phase 0 output — Phase 1 makes **no** status-vocabulary schema changes, and any expansion is implemented in Phase 6 after ADR-O7 is approved; audit/outbox tables prepared *(prep)* without workers.
- **Modules:** Database/EF model, Catalog, Orders, Discounts.
- **Dependencies:** Phase 0 decisions (collation, currency, statuses).
- **Deliverables:** additive migrations with documented backfill/validation scripts; updated model checks; migration plan + backup/recovery plan per Section 9.
- **Data-model impact:** additive columns/indexes/constraints; no destructive changes.
- **Security & integrity:** no plaintext secrets introduced; constraints validated against existing data under separate approval before enforcement.
- **Required tests:** model checks per constraint; SQL integration on a *separate approved test database* for uniqueness/concurrency/rollback; existing suite green.
- **Acceptance criteria:** no invalid rows blocked silently; concurrency conflicts return documented codes (e.g., 409/412), never silent overwrites on protected entities.
- **Risks & rollback:** enforcing a check over dirty historical data — mitigated by read-only audit scripts first. Rollback via reviewed `Down` scripts on test DBs; production rollback requires its own approval.
- **Definition of Done:** migrations applied only where separately authorized; verification evidence recorded against this phase.
- **Out of scope:** KemraDev writes without explicit approval; multi-warehouse; any payment/shipping tables beyond *(prep)*.

### Phase 2 — Identity, Roles, Permissions, and Security

- **Purpose:** Evolve single-Owner administration into role-based access suitable for an ERP team, while keeping customer identity entirely separate.
- **Scope:** permission model (roles → permissions → endpoints), admin user lifecycle (create/disable/reset via approved provisioning flows only), session/security-stamp hardening carried over, step-up confirmation for sensitive operations (approvals, period closing, credential changes), continued login rate limiting and lockout policy (open decision on lockout-DoS strategy remains).
- **Modules:** Identity & Access, Audit *(prep consumers)*.
- **Dependencies:** Phase 1; existing Owner-only authentication in `KemraApi.cs`/`AdminAuthorization.cs`.
- **Deliverables:** permission catalog, policy per admin endpoint group, tests proving non-authorized roles are rejected server-side (not merely hidden in UI).
- **Data-model impact:** Identity role/claim usage only; no customer tables here.
- **Security & integrity:** every sensitive mutation requires authenticated, authorized, audited actor; security stamps invalidate stale sessions.
- **Required tests:** authorization matrix HTTP checks; CSRF/rate-limit regressions; session revocation tests.
- **Acceptance criteria:** least-privilege roles can operate their modules and nothing else; Owner retains full control.
- **Risks & rollback:** over-permissive defaults — mitigate with deny-by-default policies. Rollback: policy changes are code/config; data untouched.
- **Definition of Done:** authorization tests green; no endpoint reachable without an explicit policy (verified structurally, as existing endpoint-guard tests do).
- **Out of scope:** customer accounts (Phase 3); public admin registration (never); SSO/external IdP unless separately approved.

### Phase 3 — Customers and Customer Account Management

- **Purpose:** First-class customer identity separate from admin identity, with guest checkout retained and safe guest-order linking.
- **Scope:** `Customers`, `CustomerAddresses`, contact verification (proof of ownership of the original email/phone), `GuestOrderLinks` with audit on every link; optional `Orders.CustomerId`; customer order history APIs; privacy/retention handling per approved policy.
- **Modules:** Customers, Orders (reference), Audit, Notifications *(prep)*.
- **Dependencies:** Phases 1–2; retention/privacy decision (8.2).
- **Deliverables:** registration/login or verified-contact account creation per the approved authentication method (ADR-O17 — password, OTP, magic link, or another approved approach); address book, link/unlink flows, admin customer views backed by real accounts (replacing latest-200 derivations).
- **Data-model impact:** new customer tables; additive nullable FK on Orders; snapshots unchanged.
- **Security & integrity:** matching email/phone alone never links an order; verification attempts rate-limited; verification secrets hashed/short-lived; every link audited with actor and method.
- **Required tests:** proof-of-ownership flows (valid/expired/wrong/replayed), link idempotency, guest checkout regression, cross-customer isolation.
- **Acceptance criteria:** a guest order becomes visible to a customer only after verified proof; audit trail shows who/when/how for every link.
- **Risks & rollback:** account-takeover via weak verification — mitigated by expiring codes and attempt limits. Rollback: additive tables; disable linking feature flag-style by configuration without data loss.
- **Definition of Done:** tests green on test DB; no change to historical snapshots.
- **Out of scope:** loyalty/points, customer wallets/credit (unless separately approved), merging duplicate accounts without policy, customer notes/tags (deferred beyond the first PH03 design as a possible future feature; inclusion requires a separate owner decision).

### Phase 4 — Catalog and Product Management (Completion)

- **Purpose:** Complete the already-implemented catalog slice to production depth.
- **Scope:** remaining catalog completion items from `BACKEND_ROADMAP.md` phases 4–5: product/variant management depth, option-group reconciliation hardening, media lifecycle, search/filter/pagination contracts, publication/archive semantics.
- **Modules:** Catalog, Media.
- **Dependencies:** Phase 1 (currency/concurrency foundations).
- **Deliverables:** hardened admin + public catalog APIs; no new bundle structures.
- **Data-model impact:** minor additive changes only (e.g., currency columns if approved in Phase 1).
- **Security & integrity:** Owner/permission-gated writes; referential protection for anything referenced by orders; archive instead of delete for sellable history.
- **Required tests:** existing catalog model/endpoint checks plus option-combination integrity and published-only public visibility tests.
- **Acceptance criteria:** admin edits appear publicly without code changes; invalid option combinations are impossible at DB level.
- **Risks & rollback:** schema drift between model/migrations — mitigated by snapshot checks in the test harness.
- **Definition of Done:** catalog test suites green; storefront consumes server catalog exclusively for in-scope pages.
- **Out of scope:** bundles; multi-currency conversion unless approved; ratings/favorites as identity features unless separately scoped.

### Phase 5 — Multi-Warehouse Inventory

- **Purpose:** Evolve single-location stock into multi-warehouse operations with counts, transfers, valuation, and accounting-ready movements.
- **Scope:** warehouses/locations; balances per warehouse; reservations per order line (explicit records where allocation/partial shipment needs them); adjustments with reasons; stock counts; inter-warehouse transfers; valuation method hooks (policy decision required); inventory posting events for accounting.
- **Modules:** Inventory, Orders (allocation), Accounting *(events prep)*.
- **Dependencies:** Phase 1 (currency/concurrency foundations). Phase 4 (catalog completion) is independent and may proceed in parallel; valuation policy decision (8.2-adjacent, accounting) blocks only the valuation deliverables.
- **Deliverables:** warehouse dimension on balances/movements; count/transfer workflows; opening-balance migration plan for the existing single warehouse.
- **Data-model impact:** additive `WarehouseId` (default warehouse backfilled under approval); new count/transfer/reservation tables.
- **Security & integrity:** `Reserved <= OnHand` invariant per warehouse; conditional reservation prevents oversell under concurrency; every quantity-affecting change writes a movement with actor/order reference.
- **Required tests:** two-order race for last unit per warehouse; transfer atomicity; count adjustment audit; `OnHand >= Reserved` enforcement.
- **Acceptance criteria:** stock is correct per warehouse under concurrent checkouts; movements fully explain every balance change.
- **Risks & rollback:** backfill errors — validated by reconciliation queries before/after. Rollback: additive; revert code to single-warehouse reads if needed.
- **Definition of Done:** reconciliation report zero-delta on test DB; existing single-warehouse flows unchanged.
- **Out of scope:** barcode/RFID hardware integrations; demand forecasting.

### Phase 6 — Orders and Order Lifecycle

- **Purpose:** Complete the order domain (currently COD guest) into the ERP order hub connected to customers, payments, shipping, and accounting events.
- **Scope:** lifecycle state machine incl. terminal states (approved policy), partial shipments hooks, cancellation semantics with inventory release, discount-consumption hooks, derived totals reconciliation, admin order APIs beyond latest-200 (pagination/filtering), order events with actor/correlation.
- **Modules:** Orders, Customers (ref), Inventory (reserve/release/ship), Discounts (consume/release hooks).
- **Dependencies:** Phase 1 foundations for the core lifecycle (the current guest/COD flow already operates on them, §2 — Phase 6 must not regress it); Phase 3 only for the optional `CustomerId` reference; Phase 5 only for multi-warehouse allocation and partial-shipment reservations; lifecycle decision (ADR-O7) blocks the status-vocabulary migration, not the design.
- **Deliverables:** documented state machine enforced server-side; check-constraint vocabulary aligned with code transitions.
- **Data-model impact:** additive references (customer, future payment/shipping links), actor columns on events; status CHECK expansion executed here (Phase 6) under approval, after ADR-O7 is decided — Phase 1 intentionally makes no vocabulary changes.
- **Security & integrity:** client-supplied totals/statuses never trusted; transitions validated against current state + `RowVersion`; events appended in the same transaction as the change.
- **Required tests:** transition matrix tests; cancellation releases stock exactly once; shipped conversion; concurrent admin updates → 412.
- **Acceptance criteria:** no illegal transition is representable via API or DB constraints; every transition leaves an event with actor.
- **Risks & rollback:** vocabulary expansion touching live orders — audit existing values first. Rollback: additive; old values remain valid subsets.
- **Definition of Done:** lifecycle tests green; admin/storefront flows pass acceptance scripts.
- **Out of scope:** payments/shipping internals (Phases 7–8); subscriptions/recurring orders unless approved.

### Phase 7 — Multi-Provider Payments and Financial Transactions

- **Purpose:** Replace COD-only assumptions with a provider-agnostic payment core where the ledger — not order status — is financial truth.
- **Scope:** providers (gateway/manual/COD) with secure credential references; payments & attempts; manual-transfer proof upload + admin review (Vodafone Cash, Etisalat Cash, InstaPay); COD collection recording; gateway initiation/capture hooks; webhook intake with signature verification and idempotent processing; refunds (partial/full per approved policy); payment selection priority configuration (decision pending).
- **Modules:** Payments, Orders, Audit, Outbox *(producer: the Payments module persists its outbox events transactionally as part of this phase; asynchronous delivery/processing is Phase 13)*.
- **Dependencies:** Phase 6; gateway choice and partial-payment decisions (8.2) block *implementation*, not this design.
- **Deliverables:** money-state machine (Authorized/Captured/PartiallyCaptured/Voided/Refunded… per approved taxonomy), ledger entries for every money movement, reconciliation views payment↔order.
- **Data-model impact:** new payments module tables (Section 4); `Orders.PaymentStatus` becomes a derived/cached projection reconciled from ledger.
- **Security & integrity:** secrets only via vault/Data-Protection-backed references with key versions and rotation; webhook signatures verified before persistence; every transition idempotent by key; approvals audited; proof media access-restricted.
- **Required tests:** duplicate submission; duplicate/late/out-of-order webhooks; proof approved after cancellation; COD not Paid before collection; partial refund arithmetic; concurrent attempts on one payment.
- **Acceptance criteria:** no path marks an order Paid without a corresponding successful ledger capture/collection; manual proof alone never changes money state.
- **Risks & rollback:** provider API misunderstanding — sandbox-first with recorded provider test evidence. Rollback: disable provider (configuration), keep ledger history immutable.
- **Definition of Done:** provider sandbox end-to-end verified; money reconciliation zero-delta in tests.
- **Out of scope:** choosing the first gateway/carrier (owner decision); storing card data (handled by providers); automatic “paid on proof” shortcuts.

### Phase 8 — Multi-Carrier Shipping and Logistics

- **Purpose:** Carrier-agnostic shipping with internal pricing and direct carrier quotes, snapshots, tracking, and returns-ready shipments.
- **Scope:** carriers/services/zones; internal rate rules (policy pending) and external quote fetching; quote expiry; order-time price snapshot; shipment creation (multiple per order), label/tracking references, tracking-event ingestion, cancellation/return states, safe retries with idempotency keys per provider operation.
- **Modules:** Shipping, Orders, Outbox *(producer: the Shipping module persists its outbox events transactionally as part of this phase; asynchronous delivery/processing is Phase 13)*, Notifications *(prep)*.
- **Dependencies:** Phase 6; carrier choice and pricing/validity decisions (8.2).
- **Deliverables:** quote→snapshot→shipment lifecycle; tracking timeline per shipment; admin shipping board backed by real shipments.
- **Data-model impact:** new shipping tables; additive quote snapshot fields on order/shipment.
- **Security & integrity:** provider credentials by secure reference; tracking numbers unique per carrier; webhook/polling ingestion idempotent; shipment events append-only.
- **Required tests:** multiple shipments per order; expired quote rejection; duplicate tracking events; cancel/return transitions; retry after provider timeout without duplicate shipment.
- **Acceptance criteria:** changing carrier prices never alters existing orders; a shipment's history is fully reconstructable.
- **Risks & rollback:** carrier API variance — adapter per carrier behind the module boundary. Rollback: disable carrier; internal pricing remains available.
- **Definition of Done:** at least internal pricing live-path verified; first external carrier sandbox-verified when chosen.
- **Out of scope:** committing to a single carrier; warehouse automation; customs/international rules unless approved.

### Phase 9 — Discounts, Campaigns, and Marketing

- **Purpose:** Extend the working global-limit coupon into the full approved discount capability set.
- **Scope:** per-customer limits (by account or verified contact), eligibility by product/collection, maximum discount amount, validity windows, minimum order value (exists), explicit stacking policy, campaign grouping *(prep)*, auditable usage/release ledger, coupon-validation rate limiting, exactly-once restoration on cancellation/refund events as applicable.
- **Modules:** Discounts, Customers (identity for limits), Orders (consumption), Audit.
- **Dependencies:** Phases 3 (customer identity for per-customer limits) and 6 (order consumption — atomic global consumption and cancellation restoration already exist today, §2). Phase 7 is required only for the refund-path release integration, which is sequenced after Phase 7 lands and does not block the rest of this phase.
- **Deliverables:** `DiscountUsages` ledger; eligibility resolution server-side; admin campaign management.
- **Data-model impact:** additive discount fields + eligibility/usage tables; existing counter reconciled or replaced by ledger-derived counts.
- **Security & integrity:** atomic conditional consumption inside the order transaction; validation endpoint rate-limited per IP/identity; codes normalized and uniqueness collation-safe.
- **Required tests:** two customers racing the last global use; per-customer limit across guest→linked orders; stacking policy matrix; release exactly-once on cancel and on refund paths.
- **Acceptance criteria:** discount amounts on orders always match server recomputation; usage history is fully auditable per code/customer/order.
- **Risks & rollback:** counter↔ledger drift — reconciliation job/checks required. Rollback: policy fields default to current behavior.
- **Definition of Done:** SQL concurrency groups (consume/release/rollback) green on test DB.
- **Out of scope:** bundles and bundle pricing; loyalty points; automatic coupons unless approved.

### Phase 10 — Procurement and Supplier Management

- **Purpose:** Complete the buy side of ERP: suppliers through receipts and invoices into inventory and AP.
- **Scope:** suppliers (+ contacts, payment terms), purchase requisitions with approvals, purchase orders/lines, goods receipts (inventory posting, partial receipts), supplier invoices (3-way match hooks), supplier returns, procurement approval workflows by role.
- **Modules:** Procurement, Inventory (receipts/returns), Accounting (AP subledger feed, Phase 11), Audit.
- **Dependencies:** Phase 5 (warehouses/receipts); Phase 2 (approver roles).
- **Deliverables:** end-to-end procure-to-receive flow; AP-ready payable records originating from receipts/invoices.
- **Data-model impact:** new procurement tables; receipt lines reference inventory movements.
- **Security & integrity:** approval segregation (requester ≠ approver where policy requires); receipts idempotent per delivery note; amounts server-computed from PO prices.
- **Required tests:** partial receipt; over/under billing match flags; return-to-supplier stock reversal; unauthorized approval rejection.
- **Acceptance criteria:** received stock and payable obligation are both provable from documents; no receipt without a movement.
- **Risks & rollback:** opening supplier balances — imported only under approved migration plan. Rollback: additive modules; disable procurement UI/API group without affecting sales.
- **Definition of Done:** test-database scenario suite green; AP handoff records verified.
- **Out of scope:** RFQ/tendering, supplier portal, automated EDI unless separately approved.

### Phase 11 — Full Accounting and General Ledger

- **Purpose:** The ERP financial core: double-entry accounting integrated with every operational module. Accounting is an approved core part of the target — not an optional add-on.
- **Scope:** chart of accounts; journal entries/lines (balanced, immutable, reversal-based corrections); general ledger reporting data; AR/AP subledgers with customer/supplier balances; expense management; financial periods with close/reopen controls; bank/payment reconciliation (against PaymentTransactions); financial statements (trial balance, P&L, balance sheet per approved formats); posting rules mapping Orders/Payments/Refunds/Inventory/Procurement/Expenses events to journals; sales invoicing includes manual admin-created sales invoices (cash/credit) sharing the same invoice, inventory-issue, collection, and posting structure as online-order sales.
- **Modules:** Accounting (**including Expense Management — owned by the Accounting module, delivered in this phase; there is no separate Expenses module**), Payments (ledger refs), Inventory (valuation postings), Procurement (AP).
- **Dependencies:** Phase 7 (payment ledger), Phase 10 (AP documents), Phase 5 (valuation); **accounting policy decisions (8.2) block implementation details** (basis, valuation method, period rules, tax treatment) — the *structure* below does not.
- **Deliverables:** posting engine with deterministic rules per source event; period-close checklist and lock enforcement; reconciliation screens/reports; opening-balance import procedure (approved, audited).
- **Data-model impact:** new accounting tables; every journal line traces to source event (type + id + correlation).
- **Security & integrity (mandatory):**
  - Every posted journal balances: total debits = total credits (DB check + service invariant).
  - Posted entries are **immutable**; corrections only via reversal/adjustment entries referencing the original.
  - GL records are distinct from payment-transaction records; reconciliation links them, never merges them.
  - Period closing blocks posting into closed periods; reopening requires high-privilege, audited action.
  - All postings transactional and auditable (actor, source event, reason).
  - No tax/regulatory policy is invented here; tax accounts/rules arrive only when approved.
- **Required tests:** balance invariant; immutability attempts rejected; reversal correctness; close/reopen blocks; AR/AP aging from documents; reconciliation match/mismatch; event→journal traceability for order/payment/refund/receipt/expense.
- **Acceptance criteria:** trial balance balances; subledger totals equal GL control accounts; every journal is traceable to its originating business event.
- **Risks & rollback:** wrong posting rules are expensive — shadow-run reports against manual calculations before reliance. Rollback: unposted drafts deletable; posted history never deleted, only reversed under approval.
- **Definition of Done:** accountant-reviewed test scenarios pass on a test DB; period-close drill completed.
- **Out of scope:** payroll, fixed-asset depreciation, tax filing/certification, multi-entity consolidation — each requires its own approved decision before entering scope.

### Phase 12 — Financial Reports and Business Intelligence

- **Purpose:** Decision-grade reporting on top of operational and accounting data, replacing latest-200 derivations.
- **Scope:** sales/margin analytics (all-time, paginated, filtered), inventory valuation/turnover reports, AR/AP aging, financial statements rendering, scheduled report snapshots *(prep)*; export formats per approved need.
- **Modules:** Reporting/BI (read-only), Accounting (statements), Orders/Inventory (operational aggregates).
- **Dependencies:** Phase 11 for financial statements; operational reports may begin after Phase 6.
- **Deliverables:** server-side aggregation endpoints + indexes; report definitions versioned.
- **Data-model impact:** indexes and possibly aggregate/read models; no writes to source-of-truth tables.
- **Security & integrity:** role-gated financial reports; numbers always reconcilable to source queries.
- **Required tests:** report totals vs. direct SQL ground truth on seeded test data; permission checks; pagination correctness.
- **Acceptance criteria:** every published figure can be traced to source records; no client-side derivation from capped lists.
- **Risks & rollback:** expensive queries — bounded with filters/indexes and timeouts. Rollback: read-only additions.
- **Definition of Done:** finance-reviewed sample reports match ground truth.
- **Out of scope:** real-time streaming analytics; external BI tooling commitments.

### Phase 13 — Audit, Notifications, Outbox, and Background Processing

- **Purpose:** Make cross-cutting reliability explicit: immutable audit, transactional outbox, notifications, and safe background work.
- **Scope:** full `AuditLogs` coverage (linking, approvals, sensitive mutations, period actions); outbox pattern for all external side-effects (notifications, provider calls, posting triggers) with leases, backoff, attempts caps, dead-letter visibility; notification templates/channels (email/SMS/WhatsApp per approved providers); background jobs (expiry sweeps, reconciliation checks, report snapshots); audit log retention and expiration enforcement (retention periods, archival/anonymization handling) implemented here **subject to the approved retention decision (ADR-O10)** — no retention period is defined by this roadmap.
- **Modules:** Audit, Notifications/Outbox, all producers.
- **Dependencies:** Phase 1 *(prep tables/fields)*; Phases 7–8 as first consumers; notification provider decision (8.2-adjacent).
- **Deliverables:** worker infrastructure with idempotent handlers; delivery tracking; operational dead-letter queue view.
- **Data-model impact:** audit/outbox/delivery tables (foundation laid in Phase 1, completed here).
- **Security & integrity:** payloads redacted (no secrets/PII over-retention); handler identity recorded; replay of a processed message is a no-op by unique key.
- **Required tests:** crash-between-commit-and-send recovery; duplicate delivery; poison message dead-letters; job re-run after failure is safe; audit completeness per sensitive action.
- **Acceptance criteria:** killing the worker mid-batch loses nothing; every external effect is traceable from outbox row to provider response.
- **Risks & rollback:** at-least-once duplicates downstream — mitigated by idempotency keys everywhere. Rollback: pause workers; outbox rows persist for later processing.
- **Definition of Done:** chaos-style tests (kill/retry/duplicate) green on test environment.
- **Out of scope:** a separate queue service/microservice workers without justification and approval; marketing automation.

### Phase 14 — External Integrations

- **Purpose:** Harden and certify each external integration (payment gateways, carriers, notification providers, storage/CDN, accounting-adjacent services) behind the modular boundaries.
- **Scope:** per-provider adapters with sandbox certification checklists, credential rotation runbooks, webhook/polling reconciliation sweeps, provider outage behavior (disable/fallback rules per approved priority policy).
- **Modules:** Payments, Shipping, Notifications, Media/Storage.
- **Dependencies:** Phases 7, 8, 13; provider choices (8.2).
- **Deliverables:** integration certification evidence per provider; runbooks.
- **Data-model impact:** adapter-local reference fields only; core schemas stay provider-neutral.
- **Security & integrity:** secrets by reference with rotation; least-privilege provider accounts; contract tests pinned to provider versions.
- **Required tests:** provider sandbox suites incl. failure injection; signature/secrets regressions.
- **Acceptance criteria:** each provider passes its sandbox checklist before production enablement.
- **Risks & rollback:** provider deprecations — adapter isolation contains blast radius. Rollback: disable provider config; data already ledgered stays valid.
- **Definition of Done:** certification evidence recorded; fallback path demonstrated.
- **Out of scope:** building integrations for unapproved providers; marketplace/social-commerce channels unless approved.

### Phase 15 — Comprehensive Testing, Security, Performance, and Production Readiness

- **Purpose:** Prove the ERP is operable safely at production scale; close the loop on environments, backups, and release process.
- **Scope:** full automated pyramid (unit/integration/concurrency/security), load testing (browsing vs. concurrent checkout measured separately), backup/restore drills, deployment/migration runbooks, monitoring/alerting review, data-retention enforcement jobs, production configuration (hosts, TLS, Data Protection key custody, trusted proxies).
- **Modules:** all.
- **Dependencies:** all prior phases relevant to the release slice.
- **Deliverables:** readiness report with measured results; restore drill evidence; go/no-go checklist.
- **Data-model impact:** none by default; index tuning only with evidence.
- **Security & integrity:** secrets inventory review; dependency/vulnerability review; audit-log integrity spot checks.
- **Required tests:** concurrency suites (last-unit/last-use/webhook races), security matrix, load thresholds defined *after* hosting choices (no invented numbers).
- **Acceptance criteria:** documented thresholds met on a production-like environment; restore succeeds within agreed objectives.
- **Risks & rollback:** untested restore is the top risk — drill before launch. Rollback: versioned releases + reviewed migration `Down` plans; financial history never rolled back destructively.
- **Definition of Done:** readiness report signed off; environments isolated (dev/test/prod) with KemraDev protections intact.
- **Out of scope:** claiming readiness from non-SQL checks alone; production database changes without explicit approval.

## 6. Cross-Phase Dependency Logic (why this order)

- **Audit/Outbox appear twice by design:** tables and actor/correlation fields are Phase 1 *(prep)* so later modules are born auditable; workers/consumers complete in Phase 13, with Phase 7 as first real producer. **Producer responsibility is explicit:** each producing module (Payments in Phase 7, Shipping in Phase 8) persists its own outbox events in the same transaction as the business change — event persistence belongs to the producer phase; only asynchronous delivery and processing belong to Phase 13.
- **Accounting design precedes accounting code:** posting-rule design starts at Phase 0/11 preparation so Payments (7) and Procurement (10) emit the right source events from day one; the GL itself lands after them.
- **Customers before advanced discounts:** per-customer limits need verified identity (Phase 3) — global limits already work today and are not regressed.
- **Orders (6) before Payments/Shipping:** both attach to a stable lifecycle and snapshot contract.

## 7. Future Task-Management Approach (documentation only)

No tasks, tickets, or tracker files are created by this document. When task management is adopted later, it must follow this scheme.

### 7.1 Hierarchy

```
Program (KEMRA Master ERP Roadmap — this document)
└── Phase (e.g., PH7)
    └── Epic (e.g., EP-PH7-PAYMENTS-CORE)
        └── Feature (e.g., FT-...)
            └── Task (e.g., TS-...)
                └── Subtask
```

- IDs are stable, prefixed, and never reused: `PH##` phase, `EP-…` epic, `FT-…` feature, `TS-…` task. References from code reviews, tests, and evidence must use these IDs.
- A phase is Done only when all its epics are Done *with evidence*; an epic likewise.

### 7.2 Task metadata (required fields)

Unique ID · Title · Description · Phase & module · Priority (Critical/High/Medium/Low) · Dependencies (task/phase IDs) · Acceptance criteria · Risk level · Status · Verification evidence (tests, checks, links) · Related architecture decisions (ADR IDs from Section 8).

### 7.3 Statuses

`Backlog` (accepted into program, not ready) · `Ready` (criteria + dependencies clear) · `In Progress` · `Blocked` (blocker named) · `In Review` (implementation complete, verification pending) · `Done` (evidence attached) · `Deferred` (explicitly postponed by decision, e.g., Bundles).

### 7.4 Progress measurement

- Phase progress = evidence-backed Done weight (tasks weighted at creation: S/M/L) — never line counts. Weights are relative effort points, not time estimates: **S = 1, M = 2, L = 3**. A task is sized at `Ready` time by expected implementation + verification effort; weights are recalibrated only when the task-management approach itself is revised, never retroactively to inflate progress.
- Report per phase: % weight Done, blocked count with reasons, test-evidence coverage, and open decision blockers.
- A task cannot move to Done without: acceptance criteria met, required tests passing, verification evidence linked, and decision-register impact checked.

### 7.5 Adoption — project-management tracker (Stage 5; linked in Stage 6)

The scheme in this section was adopted in Stage 5 (2026-12-10) as the
operational register in `project-management/` (`README.md` rules,
`TRACKER.md` register, `CHANGELOG.md` log). This Master Roadmap remains the
highest-level source of truth for scope, decisions (Section 8), phases
(Sections 2A/5), and verified implementation status (Section 2B). The tracker
is subordinate to it. It maintains operational records for phases, epics,
features, tasks, and subtasks, including stable IDs, dependencies, statuses,
and evidence pointers. It does not change scope, decisions, phases, or
verified status, and its adoption does not imply that any tracked task,
Feature, Epic, or Phase is implemented or verified; completion follows §7.4
and Section 11 with evidence and is recorded through Section 10/12 governance.

Tasks and subtasks are records inside the single `TRACKER.md` register; no
separate per-task files exist. Tracker IDs use the zero-padded canonical
forms defined in `project-management/README.md` §3 (for example `PH07` for
Master Phase 7) and reference the stable IDs defined by this Roadmap and the
tracking scheme in this section.

## 8. Architecture Decision Register

### 8.1 Approved decisions (authoritative)

| ID | Decision |
|---|---|
| ADR-A1 | KEMRA is a **full ERP system including full accounting** — not merely an e-commerce site. Target covers sales, procurement, inventory, logistics, payments, accounting, financial reporting, administration. |
| ADR-A2 | **Modular Monolith** first; no microservices without documented justification + explicit approval. Clear module boundaries and data ownership; critical rules enforced in backend/database. |
| ADR-A3 | Customer identity is **separate** from administrative Identity. Guest checkout supported. |
| ADR-A4 | Guest orders link to accounts **only after proof of ownership** of the original contact method; email/phone match alone is insufficient; every link is audited. |
| ADR-A5 | Payments are **multi-provider from the start**: electronic gateways, manual transfers (Vodafone Cash, Etisalat Cash, InstaPay), COD; attempts, ledger transactions, verified idempotent webhooks, refunds per approved policy. |
| ADR-A6 | Payment proof upload ≠ success. Manual payments require admin approval. COD becomes Paid only on recorded collection. Electronic payments become Paid per verified capture/settlement. Order status is never sole financial truth. |
| ADR-A7 | Provider credentials by **secure reference only**; never plaintext secrets in ordinary DB columns. |
| ADR-A8 | Shipping is **multi-carrier from the start**: KEMRA internal pricing + direct carrier quotes; multiple shipments per order; quote expiry; price snapshot at order creation; tracking; cancellation/returns; safe idempotent retries. |
| ADR-A9 | Discounts support global + per-customer limits, validity, product/collection eligibility, minimum order value, maximum discount amount, explicit stacking policy, server-side calculation, atomic consumption, idempotency, validation rate limiting, auditable usage/release, exactly-once restoration. |
| ADR-A10 | **Full accounting is core**: chart of accounts, journals/lines, GL, AR/AP, customer/supplier balances, expenses, financial periods, close/reopen controls, reconciliation, financial statements; integrated with orders/payments/refunds/inventory/procurement/expenses. |
| ADR-A11 | Accounting invariants: posted entries balance (debits = credits) and are **immutable**; corrections via reversal/adjustment; payment ledger ≠ GL (separate concepts, reconciled); entries traceable to source events; no invented tax/accounting/regulatory policy. |
| ADR-A12 | **Bundles are deferred**: no bundle tables/columns/relationships/tasks in the current target architecture. |
| ADR-A13 | Procurement module (suppliers, requisitions, POs, receipts, supplier invoices/returns, AP integration, approvals) is part of the future target. |
| ADR-A14 | Inventory designs for **future multi-warehouse** operation (balances, movements, reservations, adjustments, counts, transfers, valuation, accounting integration) even while operating one warehouse initially. |
| ADR-A15 | Database/environment protections in Section 9 are permanent rules. |
| ADR-A16 | Shopify is the functional/UX reference for the admin panel only (features and UI behavior); it does not determine ERP architecture, technology, or data model. Kemra-specific ERP capabilities outside Shopify scope are governed by this Roadmap, and explicit owner-requested deviations are recorded. |
| ADR-O16 | **Approved 2026-12-10 (owner decision; recorded here from §8.2). Currency and monetary precision:** EGP is the only active operating and accounting currency initially. All monetary amounts are stored as integer piasters (minor units), using suitable integer types (e.g. BIGINT/long) where required. Financial calculations must preserve two decimal places and must not use binary floating-point types for money. Percentage discounts, fixed discounts, taxes, shipping, refunds, allocations, and invoice totals must follow a documented deterministic rounding and allocation policy. Financial documents retain an explicit currency-code / transaction-currency snapshot. Future multi-currency extensibility is allowed in the design, but FX conversion and multi-currency accounting remain disabled until separately approved. No future FX rates, rounding rules beyond the required precision, or multi-currency accounting behavior are decided here. **Technical alignment recorded 2026-12-10:** new monetary amounts are stored as BIGINT integer piasters (EGP × 100); intermediate calculations use decimal (never float/double) with a single final rounding to the nearest piaster using MidpointRounding.AwayFromZero; new percentage fields support four decimal places; distribution to lines uses Largest Remainder with deterministic tie-break by stable LineNumber, then ID, guaranteeing sum(lines) = document total; original amount snapshots are retained for refunds, allocations, and accounting reversals (never recomputed). Historical decimal columns are NOT converted in this stage; any historical conversion requires a separate migration plan and separate approval. Documented edge tests: zero, 100%, discount exceeding total, tied remainders, partial refund, four-decimal percentages. |
| ADR-O11 | **Approved 2026-12-10 (owner decision; recorded here from §8.2). Text comparison and identity:** case-insensitive comparison for relevant text identifiers. Email identity comparison must be case-insensitive, so differently cased forms of the same email cannot create separate identities. The original user-entered value is preserved for display where appropriate. Database collation alone must not be assumed to perform all email normalization or Unicode normalization. Arabic normalization, accent behavior, trailing-space handling, and the exact SQL Server collation selection must be documented and verified for compatibility with the existing schema, indexes, and data before PH01 schema freeze; no specific SQL Server collation is selected without that check. **Technical alignment recorded 2026-12-10:** the preliminary direction for NEW databases is `Arabic_100_CI_AS`; this is NOT a final adoption and must not be applied to the existing schema. No existing collation or text index is changed in this stage. Emails, codes, and slugs are normalized at application level (trim + case-fold), original values are preserved for display, and NormalizedEmail prevents differently-cased duplicate identities. Arabic text, diacritics, trailing spaces, and Unicode normalization behavior must be tested, and the final collation selection remains conditioned on compatibility verification with SQL Server, EF Core, existing data, and existing indexes. **D9 final architecture decision (owner-approved policy, recorded 2026-12-12):** identity is the stable internal `CustomerId`/`SupplierId` — email is a contact/verification attribute, never the customer identity, and changing it never creates a new customer. Email comparison is case-insensitive through authoritative application normalization (trim + invariant case-fold; display value preserved; no dot/plus-addressing stripping, no accent folding, no unapproved Unicode normalization), so accent-only-distinct emails remain **distinct** identities. Supplier Code remains application-uppercased ASCII (deterministic without special collation). Identity matching and human-readable search are separate concerns; names are never identity keys. **No existing database collation is changed and `Arabic_100_CI_AS` is not applied to any existing schema.** The selected comparison strategy (proposed architecture, NOT yet implemented — requires a future separately authorized migration) is a narrowly scoped deterministic collation on identity-normalized columns only: `Latin1_General_BIN2` on `CustomerContacts.NormalizedValue` and `ContactChallenges.DestinationNormalized` (values are app-normalized before persistence, so BIN2 preserves exactly case-folded, accent-sensitive, trailing-space-free equality deterministically in every environment; phone values in the same column are digits/`+` and unaffected in behavior). All other columns keep inheriting the database default; search/display behavior is unchanged. Remaining evidence gates (all still UNKNOWN, none measured by this decision): actual collation of `KemraBatch1Verification_20261212`, of `KemraDev`, and of production — each requires separately authorized read-only evidence before any live schema freeze or migration. This decision implements no code or schema change. |

### 8.2 Open decisions (not invented here)

For each: architectural impact, and whether it blocks **design closure** or only **implementation** of the affected phase.

| ID | Open decision | Architectural impact | Blocks |
|---|---|---|---|
| ADR-O1 | First payment gateway for operation/testing | Adapter scope, webhook shapes, settlement semantics in Phase 7 | Implementation of Phase 7 gateway path (manual/COD design proceeds) |
| ADR-O2 | First shipping carrier | Adapter + quote/tracking contracts in Phase 8 | Implementation of Phase 8 external path (internal pricing proceeds) |
| ADR-O3 | Payment-provider selection priority/order | Checkout orchestration + fallback rules | Phase 7 checkout wiring; core ledger design unaffected |
| ADR-O4 | Whether partial payments are allowed | `Payments` cardinality per order; `PartiallyPaid` states; AR integration | Phase 7 money-state design closure |
| ADR-O5 | Shipping pricing rules (zones, weights, free-shipping thresholds) | Quote engine inputs; internal rate tables | Phase 8 pricing implementation |
| ADR-O6 | Tax and invoicing policies | Tax lines on orders/invoices; GL tax accounts (Phase 11) | Phase 11 tax posting; order tax stays a snapshot amount until decided |
| ADR-O7 | Order lifecycle & terminal states | State machine + CHECK vocabularies (Phases 1/6). Vocabulary *design* belongs to Phase 0; *schema/migration* implementation is deferred to Phase 6, after this decision is approved | Phase 6 implementation (and any Phase 1 claim of vocabulary schema changes); Phase 0 design may proceed |
| ADR-O8 | Refund & cancellation policy after shipping | Refund states, return flows, stock re-entry | Phase 7 refunds + Phase 8 returns implementation |
| ADR-O9 | Webhook retry & late-confirmation policy | `WebhookEvents` retry/DLQ + money-state timing | Phase 7 implementation detail (structure ready) |
| ADR-O10 | Data retention & privacy (PII, audit, proofs) | Customer/contact storage, hashing, TTL/anonymization jobs | Phase 3 closure; audit retention in Phase 13 |
| ADR-O11 | **DECIDED 2026-12-10 — see §8.1** (case-insensitive text/email identity comparison; display value preserved; `Arabic_100_CI_AS` is the preliminary direction for new databases only — not a final adoption, and no existing collation or text index changes in this stage; exact SQL Server collation still to be documented and verified). **D9 architecture decision recorded 2026-12-12 in §8.1** (narrow deterministic identity-column strategy for a future migration; not implemented; per-database collation evidence still UNKNOWN) | Case-sensitivity of slug/code/email uniqueness everywhere | Uniqueness principle decided; exact collation selection must be documented and verified against existing schema/indexes/data before PH01 schema freeze |
| ADR-O12 | Shipping quote validity duration | `ShippingQuotes.ExpiresAt` default + checkout UX | Phase 8 implementation detail |
| ADR-O13 | Accounting policies & period rules (basis, valuation method, close calendar, reopen authority) | Posting rules, valuation, period controls | **Phase 11 implementation** (structure approved now) |
| ADR-O14 | Lockout-DoS strategy (2FA vs. progressive delay vs. per-account limits) + recovery | Phase 2 login policy | Phase 2 enhancement only; current login remains |
| ADR-O15 | Notification channels/providers | Phase 13 templates/deliveries | Phase 13 implementation, not structure |
| ADR-O16 | **DECIDED 2026-12-10 — see §8.1** (EGP only initially; integer-piasters storage; currency snapshot retained; FX and multi-currency accounting disabled pending separate approval) | Catalog prices, Discounts, Payments, and GL carry per-record currency snapshot; conversion/reporting rules remain disabled (§4 Catalog, Phase 1) | **Design closure for Phase 1 currency handling**; later phases inherit the approved scope |
| ADR-O17 | Customer authentication method: password, OTP, magic link, or another approved approach | `Customers` identity schema, verification flows, session/token design, and whether guest-link proof (ADR-A4) reuses the same mechanism (Phase 3) | **Phase 3 design closure** (account creation/login); guest checkout and data-model structure proceed without it |
| ADR-O18 | Media storage provider and CDN (durable object/file storage selection) | Where uploaded media bytes live long-term, URL/access model, and CDN behavior (Phases 4, 14, 15); current local file storage is a development placeholder, not a decision | Phase 14 implementation and production readiness (Phase 15); catalog/media APIs function against the local provider meanwhile. **No provider is selected by this roadmap** |
| ADR-O19 | RequestHash keying for checkout idempotency (currently unkeyed SHA-256): keyed HMAC-SHA-256 or keep unkeyed; if keyed — key custody (secure reference, never in DB/Git), rotation, and legacy-hash verification window | Offline guessability of stored hashes over low-entropy customer/cart payloads vs key-management/rotation and legacy-row handling (PH06 idempotency) | Implementation hardening only; current PH06 COD slice operates unkeyed and is not blocked, but any keying migration needs its own approved plan |

### 8.3 Superseded / conflicting statements in older documentation

Older documents remain historical records and are **not silently rewritten**. Conflicts and their authoritative resolution:

1. **`Customers` table absence.** Older text correctly recorded “no Customers table” as a *current-state* decision for the guest-only slice. The approved target (ADR-A3/A4) supersedes this as the long-term direction: customer accounts are now in scope (Phase 3). Current code facts are unchanged.
2. **“COD only / Paid after delivery” operational rules** in current code/docs describe the implemented slice, not the target. ADR-A5/A6 supersede them for the target architecture; Phase 7 replaces the rule per payment-method semantics.
3. **Migration counts and `KemraDev` applied-state** differ between document sections written at different times (12 vs. 13 source migrations; varying applied claims). Authoritative handling: *source facts* = 13 migration files in the repo at writing; *database state* = unknown until a separately authorized read. Never act on the older claims. **Update (2026-12-11 reconciliation, documentation only):** source facts in the current working tree are now **15 migration files / 30 tables** (13 tracked + untracked `20261211084158_PH01FoundationPrep` and `20261211104709_AddAdminAccountLifecycle`); the historical 12-vs-13 statements above are preserved as history. *Database state remains unknown* — no database was contacted for the reconciliation, and §2B row 2a stays **Needs Verification**. Source Code State must never be reported as Live Database State.
4. **Order status vocabularies** in current CHECK constraints (`New/Confirmed/Cancelled`, `Pending/Paid`, fulfillment set) are the *implemented slice*; the target vocabulary is an open decision (ADR-O7) to be expanded additively in Phase 1/6 — not a silent rewrite of history.

## 9. Database and Environment Protection (permanent rules)

1. **`KemraDev` is the primary development database.** It must **never** be treated as a disposable test database: never drop, replace, overwrite, reset, or bulk-rewrite it.
2. **No migrations, seeds, scripts, or data writes against any real database without explicit approval for the specific operation.** Approval for one operation does not carry to the next.
3. Destructive migration, rollback, concurrency, and recovery testing use **separate approved test databases only** (disposable, named, and cleaned up by plan).
4. Existing test databases and backups are preserved; cleanup happens only under an explicit, recorded plan.
5. **Production is isolated** from development and testing: separate credentials, hosts, and data; no shared connection strings or secrets.
6. Every database-changing phase requires, *before* execution: a documented migration plan (up + reviewed down/rollback), backup/recovery plan, data-validation queries, and explicit approval.
7. This roadmap authorizes nothing by itself. Reading this document is never permission to connect to a database.

## 10. Document Maintenance and Governance

- This file (`docs/KEMRA_MASTER_ERP_ROADMAP.md`) is the **central long-term ERP roadmap**.
- `docs/BACKEND_ROADMAP.md` remains the **backend implementation history and evidence record**; `docs/BACKEND_DATA_MODEL.md` remains the **detailed data-model reference**; `docs/ADMIN_SHOPIFY_ROADMAP.md` remains the admin-panel reference. The Master Roadmap links to them and does not duplicate their detail.
- When an approved decision changes: update Section 8 first, then impacted phases, then the detailed documents — in the same reviewed change where practical.
- When a phase completes: record its status and verification evidence in this document's revision history (Section 12) and in the detailed roadmap. **Done requires tests and evidence** — code generation alone never suffices.
- Task tracking references stable IDs (`PH##`, epics/features/tasks per Section 7; adopted register: `project-management/TRACKER.md`, §7.5). Tracker status changes are logged in `project-management/CHANGELOG.md`; they do not by themselves change §2B verified status.
- Historical implementation facts in older documents are preserved; supersession is recorded in 8.3 rather than rewriting history.

## 11. Global Acceptance Standards

Every phase additionally obeys: backend/database enforcement of critical rules; idempotency where retries exist; auditability of consequential changes; concurrency tests where races are possible; no fixture/seed data in real databases; no secrets in Git, logs, or ordinary columns; and explicit approval before any real-database change. A phase that cannot demonstrate its acceptance criteria with automated tests on an approved test database is not Done, regardless of code volume.

## 12. Revision History

| Date | Change |
|---|---|
| 2026-12-10 | Initial creation. Records verified current state (27 tables, 13 source migrations, COD guest slice), target modular-monolith ERP with full accounting, Phases 0–15, task-management approach (no tasks created), decision register (ADR-A1…A15, ADR-O1…O15, superseded items in 8.3), and permanent database/environment protections. Documentation only; no code, schema, or database changes. |
| 2026-12-10 | Clarification pass (documentation only): added ADR-O16 (currency policy) and ADR-O17 (customer authentication method); resolved Phase 1/ADR-O7 ambiguity (vocabulary design in Phase 0, schema migration in Phase 6); made Phase 7/8 outbox *producer* responsibilities explicit (persistence in the producing module, processing in Phase 13); de-serialized Phases 5/6/9 dependencies where safe; added audit retention/expiration enforcement to Phase 13 scope subject to ADR-O10; clarified production provisioning is working-tree-only and uncommitted; defined S/M/L weights (1/2/3); assigned Expense Management ownership to the Accounting module in Phase 11. No approved decision was changed. |
| 2026-12-10 | Stage 3 Step 1 (documentation only, this file only): adopted Master Phases 0–15 as the sole official numbering with a cross-document mapping to historical phase numbers (§2A); added the unified verified-implementation status register (§2B, 21 features, counts instead of percentages, live-database state explicitly unverified); added ADR-O18 (media storage/CDN provider — open, no provider selected). No approved decision changed; no historical content rewritten. |
| 2026-12-10 | Stage 6 (documentation only): linked the Stage 5 `project-management/` tracker from §7.5 and §10 as a subordinate operational record under this Roadmap. No scope, decision, phase, or verified status changed; linking creates no tasks and completes none. |
| 2026-12-10 | Stage U1 (documentation only): recorded owner preliminary decisions — G1 RequestHash keying stays officially open (ADR-O19; no code/behavior change), G2 legacy browser banners fallback retained temporarily (migrate/retire undecided), G3 Shopify adopted as admin-panel functional/UX reference only (ADR-A16; not ERP architecture/data model), G4 customer notes/tags deferred beyond first PH03 design as possible future feature. No scope/status beyond these recordings changed. |
| 2026-12-10 | Recorded owner decisions ADR-O16 and ADR-O11 (documentation only): O16 approved — EGP only initially, integer-piasters (BIGINT/long) monetary storage with two-decimal deterministic calculation and no binary floating-point for money, documented rounding/allocation policy required, currency snapshot retained, FX/multi-currency disabled pending separate approval. O11 approved — case-insensitive text/email identity comparison with display-value preservation; Arabic/Unicode normalization, accent and trailing-space behavior, and the exact SQL Server collation to be documented and verified against the existing schema, indexes, and data before PH01 schema freeze (no collation selected here). Promoted from §8.2 open decisions to §8.1 approved decisions; §8.2 rows retained as decided pointers. No phase sequence, implementation status, or live-database claim changed; no code or schema change made. |
| 2026-12-10 | Technical alignment recorded for ADR-O16/O11 (documentation only): O16 calculation policy — BIGINT integer piasters for new money, decimal intermediates (never float/double), single final rounding to nearest piaster with MidpointRounding.AwayFromZero, four-decimal places for new percentages, Largest Remainder line distribution with deterministic tie-break by stable LineNumber then ID guaranteeing sum(lines) = document total, original amount snapshots retained for refunds/allocations/reversals, documented edge tests (zero, 100%, discount exceeding total, tied remainders, partial refund, four-decimal percentages); historical decimal columns are not converted in this stage (separate migration plan + separate approval required). O11 — `Arabic_100_CI_AS` recorded as the preliminary, conditional direction for NEW databases only (not a final adoption, not applied to the existing schema); no existing collation/text-index changes in this stage; application-level normalization for email/codes/slugs with display preservation and NormalizedEmail; Arabic/diacritics/trailing-space/Unicode tests required; final collation selection conditioned on SQL Server/EF Core/data/index compatibility checks. No code, schema, or database change made. |
| 2026-12-11 | Documentation reconciliation applied (documentation only): updated §2/§2B table and migration counts to the working-tree source state (30 tables / 15 source migrations), recorded PH01 `RowVersion` extension to Category/Collection/Variant/Discount/StoreSettings (+ prep tables), moved §2B #5 RBAC and #18 Audit/Outbox from Not Started to Partially Done with remaining work stated (session/logout still OwnerOnly and no frontend users UI for #5; prep tables have no writers/workers for #18), clarified Source Code State vs Live Database State (row 2a remains Needs Verification; no database contacted), and updated §8.3 item 3 and status counts. Historical statements preserved. No code, schema, migration, or database change made. |
| 2026-12-11 | Batch A foundation & identity implemented (code + tests, working tree): dedicated #14 migration runner (disabled by default, mirrors #15 gates), Session/Logout opened to authenticated admins, transactional fail-closed audit writers for the six lifecycle events, Admin Users UI (route/service/page/tests), disabled-account tests T1–T5; targeted suites executed and passed (`admin-auth-endpoints`, `admin-owner-session`, `admin-permission-matrix`, `admin-g4-migration14-runner`, `admin-g4-migration15-runner`, `admin-kemra-http-e2e`, frontend 71 tests). Separately, the authorized read-only live inspection verified KemraDev at exactly the 13 tracked migrations — §2B #2a moved to Done — Verified and counts updated. No migration applied, no database written, no Git staging/commit in Batch A execution; disposable drill and KemraDev application remain pending separate approvals. Bundles remain deferred (ADR-A12). |
| 2026-12-11 | Batch A SQL runtime verification completed (evidence documentation): authorized one-time drill on disposable `Kemra_Phase1_Disposable_20261210_PH01A001` (LocalDB `(localdb)\KEMRA-P1-Verify`, DB_ID 13) executed 17:55 +02:00 — exit 0, 7/7 checks passed (lifecycle HTTP, literal cookie replay, six audit events, forced-failure SQL rollback with original SecurityStamp preserved); all 15 migrations applied by the suite. Raw logs retained at `%TEMP%\kemra-drill-stdout.log` / `kemra-drill-stderr.log`. PH01A001 is now preserved evidence, not reusable for reruns without fresh approved provisioning; KemraDev unchanged (13 applied). §2B #2/#18 evidence updated accordingly. |
| 2026-12-12 | PH00 formal freeze recorded (documentation only): owner adoption of `docs/PH00_TARGET_BLUEPRINT.md` **Part II** as the governing frozen architecture blueprint for subsequent implementation. Historical Part I remains reference material and does not override Part II. This freeze applies to the approved architectural baseline only — it does not complete open implementation gates (PH01 collation evidence/D9 gates, per-phase migration approvals) or pre-decide any future ADR. |
