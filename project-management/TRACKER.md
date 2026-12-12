# KEMRA — Task Tracker (Stage 5, v1)

Execution task register for the KEMRA Master ERP program. Rules, statuses,
weights, dependencies, and update discipline are defined in
[`README.md`](README.md), which follows Master Roadmap §7. The Master Roadmap
([`../docs/KEMRA_MASTER_ERP_ROADMAP.md`](../docs/KEMRA_MASTER_ERP_ROADMAP.md))
remains the sole authority for scope, decisions, and verified implementation
status (§2B). **Nothing in this file marks a Feature complete.**

Conventions used below:

- Phase titles and dependencies are copied from Master §5 (lines 168–185).
- Feature titles reference Master §2B rows. The §2B column is a **scope
  reference only** — §2B statuses are deliberately not reproduced here as
  task statuses, and no Feature below is "Done" by virtue of this register.
- Tasks (TS) appear only where the work is already clearly identifiable in
  Master §2B/§5 or `BACKEND_ROADMAP.md`. Unconfirmed details stay uncreated.
- Priority and Weight are `—` until a task becomes `Ready`
  (see `README.md` §5–§6). No progress percentage is reported in v1.

## 1. Phase register (Master §5; IDs PH00–PH15)

| Phase | Title (Master §5) | Depends on (§5) |
|---|---|---|
| PH00 | Architecture, Requirements & Target Data Model | — |
| PH01 | Database Foundation & Data Integrity | PH00 |
| PH02 | Identity, Roles, Permissions & Security | PH01 |
| PH03 | Customers & Customer Account Management | PH01, PH02 |
| PH04 | Catalog & Product Management (completion) | PH01 |
| PH05 | Multi-Warehouse Inventory | PH01 |
| PH06 | Orders & Order Lifecycle | PH01; PH03/PH05 for specific references (§5) |
| PH07 | Multi-Provider Payments & Financial Transactions | PH06 |
| PH08 | Multi-Carrier Shipping & Logistics | PH06 |
| PH09 | Discounts, Campaigns & Marketing | PH03, PH06; PH07 only for refund-path (§5) |
| PH10 | Procurement & Supplier Management | PH05 |
| PH11 | Full Accounting & General Ledger | PH07, PH10 |
| PH12 | Financial Reports & Business Intelligence | PH11; operational reports may start after PH06 |
| PH13 | Audit, Notifications, Outbox & Background Processing (full) | PH01, PH07, PH08 |
| PH14 | External Integrations | PH07, PH08, PH13 |
| PH15 | Comprehensive Testing, Security, Performance & Production Readiness | all |

## 2. Epic and Feature register (inventory from Master §2B)

One Epic per phase in v1, named from the Master §5 phase scope. Features are
the Master §2B inventoried items (rows #1–#21, including #2a); historical
phase numbers from older documents are not used (§2A).

| Epic | Feature | Feature title (Master §2B) | §2B ref |
|---|---|---|---|
| EP-PH00-ARCHITECTURE-DATA-MODEL | FT-PH00-ARCHITECTURE-DATA-MODEL-01 | Architecture & Target Data Model | #1 |
| EP-PH01-DATABASE-INTEGRITY | FT-PH01-DATABASE-INTEGRITY-01 | Database foundation & integrity | #2 |
| EP-PH01-DATABASE-INTEGRITY | FT-PH01-DATABASE-INTEGRITY-02 | Live Database Migration State | #2a |
| EP-PH02-IDENTITY-SECURITY | FT-PH02-IDENTITY-SECURITY-01 | Admin identity — Owner authentication | #3 |
| EP-PH02-IDENTITY-SECURITY | FT-PH02-IDENTITY-SECURITY-02 | Production first-Owner provisioning CLI | #4 |
| EP-PH02-IDENTITY-SECURITY | FT-PH02-IDENTITY-SECURITY-03 | Fine-grained RBAC / permissions | #5 |
| EP-PH03-CUSTOMERS-ACCOUNTS | FT-PH03-CUSTOMERS-ACCOUNTS-01 | Customers & guest linking | #6 |
| EP-PH04-CATALOG-MANAGEMENT | FT-PH04-CATALOG-MANAGEMENT-01 | Catalog foundation | #7 |
| EP-PH04-CATALOG-MANAGEMENT | FT-PH04-CATALOG-MANAGEMENT-02 | Catalog completion enhancements | #8 |
| EP-PH05-MULTI-WAREHOUSE-INVENTORY | FT-PH05-MULTI-WAREHOUSE-INVENTORY-01 | Single-warehouse inventory operations (P5 base) | #9 |
| EP-PH05-MULTI-WAREHOUSE-INVENTORY | FT-PH05-MULTI-WAREHOUSE-INVENTORY-02 | Multi-warehouse inventory & valuation | #10 |
| EP-PH06-ORDERS-LIFECYCLE | FT-PH06-ORDERS-LIFECYCLE-01 | Orders & guest COD checkout | #11 |
| EP-PH07-PAYMENTS-CORE | FT-PH07-PAYMENTS-CORE-01 | Payments — gateways, manual, COD ledger, refunds, webhooks | #12 |
| EP-PH08-SHIPPING-LOGISTICS | FT-PH08-SHIPPING-LOGISTICS-01 | Shipping — carriers, quotes, shipments | #13 |
| EP-PH09-DISCOUNTS-CAMPAIGNS | FT-PH09-DISCOUNTS-CAMPAIGNS-01 | Discounts | #14 |
| EP-PH10-PROCUREMENT-SUPPLIERS | FT-PH10-PROCUREMENT-SUPPLIERS-01 | Procurement & suppliers | #15 |
| EP-PH11-ACCOUNTING-GL | FT-PH11-ACCOUNTING-GL-01 | Full Accounting & GL | #16 |
| EP-PH12-FINANCIAL-REPORTS-BI | FT-PH12-FINANCIAL-REPORTS-BI-01 | Financial reports & BI | #17 |
| EP-PH13-AUDIT-NOTIFICATIONS-OUTBOX | FT-PH13-AUDIT-NOTIFICATIONS-OUTBOX-01 | Audit / Notifications / Outbox / Jobs | #18 |
| EP-PH14-EXTERNAL-INTEGRATIONS | FT-PH14-EXTERNAL-INTEGRATIONS-01 | External integrations | #19 |
| EP-PH14-EXTERNAL-INTEGRATIONS | FT-PH14-EXTERNAL-INTEGRATIONS-02 | Media storage (local) | #20 |
| EP-PH15-PRODUCTION-READINESS | FT-PH15-PRODUCTION-READINESS-01 | Production readiness | #21 |

## 3. Task register

### 3.1 Open tasks (Backlog / Ready / In Progress / In Review)

| ID | Title | Parent | Phase | Priority | Weight | Status | Dependencies | Related ADRs | Risks | Owner | Last Updated |
|---|---|---|---|---|---|---|---|---|---|---|---|
| TS-PH01-DATABASE-INTEGRITY-02-01 | Authorized read-only check of live migration history | FT-PH01-DATABASE-INTEGRITY-02 | PH01 | — | — | Done | Explicit owner approval for any database inspection (Master §9; §2B row 2a) | ADR-O11, ADR-O16 (future changes only, per §2B #2a) | Acting on conflicting historical applied-state claims (§8.3) | | 2026-12-11 |
| TS-PH02-IDENTITY-SECURITY-02-01 | Real-CLI production-path TTY drill for first-Owner provisioning | FT-PH02-IDENTITY-SECURITY-02 | PH02 | — | — | Backlog | Owner approval to run the real CLI; TTY runbook (§2B row 4) | — | TTY automation limits; credential handling during drill | | 2026-12-10 |
| TS-PH03-CUSTOMERS-ACCOUNTS-01-01 | Batch 1 party master data implemented in source (customers/contacts/addresses, suppliers/contacts/addresses, VerifyContact challenges, nullable `Orders.CustomerId`, admin APIs + frontend); all 16 migrations applied to the isolated disposable verification DB only and dedicated SQL verification completed there (`party-sql` 11/11); live migration pending separate authorization | FT-PH03-CUSTOMERS-ACCOUNTS-01 | PH03 | — | — | Done | Separate explicit authorization for any live migration application; ADR-O11 collation evidence (D9) before schema freeze | ADR-A3, ADR-A4, ADR-O11, ADR-O16, ADR-O17 | Concurrency/audit-failure proof pending; D9 architecture decision recorded 2026-12-12 (evidence gates remain) | Owner | 2026-12-12 |
| TS-PH02-IDENTITY-SECURITY-02-02 | Password-reset command for Owner provisioning (separate approval) | FT-PH02-IDENTITY-SECURITY-02 | PH02 | — | — | Backlog | Separate explicit approval; related: TS-PH02-IDENTITY-SECURITY-02-01 | — | Credential recovery abuse; must add no HTTP reset path | | 2026-12-10 |

**Acceptance criteria and evidence**

- **TS-PH01-DATABASE-INTEGRITY-02-01** — Acceptance: an authorized read-only
  check of the live migration history is performed and recorded (source,
  date, scope) *before* any migration operation is planned or claimed; the
  check itself is read-only — any migration/write needs separate approval
  (Master §9). Evidence: completed 2026-12-11 — authorized read-only live
  inspection verified KemraDev at exactly the 13 tracked migrations
  (ProductVersion 10.0.15, last `…ExpandBannersForHeroContent`); §2B row 2a
  moved to **Done — Verified** (Master §12). Follow-on disposable drill on
  PH01A001 (separate authorization) applied #14/#15 there and passed 7/7 SQL
  lifecycle/audit/rollback checks; KemraDev itself was not modified.
- **TS-PH02-IDENTITY-SECURITY-02-01** — Acceptance: the real
  `--provision-owner-production` CLI succeeds through an interactive TTY on
  the production path (mirror-harness evidence does not count) and the run
  is recorded with its scope; the TTY gate is not bypassed
  (`BACKEND_ROADMAP.md` production-provisioning closeout).
  Evidence (partial, explicitly **not** CLI success): gate/parsing checks
  and documented mirror-harness R1/R2 runs; real CLI production-path
  success remains NOT RUN (§2B row 4).
- **TS-PH03-CUSTOMERS-ACCOUNTS-01-01** — Acceptance: Batch 1 party masters implemented end-to-end in source (7 tables + nullable `Orders.CustomerId`, fail-closed party audit, four-eyes VerifyContact challenges, customers/suppliers admin APIs + frontend, no-DB tests passing); guest-order linking execution and customer auth explicitly deferred. Evidence: source implementation 2026-12-12 (`Endpoints/CustomersEndpoints.cs`, `Endpoints/SuppliersEndpoints.cs`, migration source `20261212104727_AddBatch1PartyMasterData` generated without DB connection, **not applied**); `party-model`/`party-endpoints` suites and frontend tests executed without database access; dedicated SQL verification completed 2026-12-12 under separate authorization: `party-sql` **11 passed / 0 failed / 0 skipped** (exit 0) against the isolated disposable database `KemraBatch1Verification_20261212` on `DESKTOP-OJ3U2B4` (DB_ID 12) with all 16 migrations applied there only; the five previously blocked scenarios reached and passed their complete downstream assertions after two test-only harness corrections (in `PartySqlEndpointChecks.cs`: `eTag` JSON property parsing; translatable server-filtered replay-audit query) — no application-code changes were required; backend build succeeded with 0 errors. `KemraDev` and production were not accessed or migrated. Still pending: D9 collation evidence, concurrency and audit-failure rollback proof, live migration. Master §2B #6/#15 remain **Partially Done** (unchanged by this evidence). **Formal Batch 1 source-implementation closure recorded 2026-12-12** (review verdict READY WITH EXPLICIT DEFERRED GATES, based on previously captured evidence not re-executed for closure; D9 BIN2 implementation/evidence, concurrency and audit-failure proof, live migration, and Git staging/commit remain open deferred gates).
- **PH02 formal closure record (2026-12-12)** — **PH02 — IMPLEMENTED WITH EXPLICIT DEFERRED GATES** (independent read-only audit completed; feature status remains Partially Done per Master §2B #5). Implemented in source: additive session roles/permissions, frontend permission-aware guards/navigation, Owner-only employee password reset with stamp rotation (no employee self-service), login/logout audit, banner/media/store-settings audit writers. Evidence (previously captured, not re-executed for closure): build 0 errors; party-model 12/12; party-endpoints 16/16; admin-auth-endpoints 29/29; frontend 81/81 + build PASS; session-state PASS; lint 8 pre-existing. SQL-backed verification completed 2026-12-12: ph02-sql — 10 passed, 0 failed, 0 skipped, on authorized disposable database KemraPH02Verification_20261212 (DB_ID 13). Database retained; test fixtures cleaned. No live database was touched. Deferred/open: category/collection audit completion (Phase 13), step-up policy, ADR-O14/O10, customer authentication/recovery (Batch 6/ADR-O17), D9 evidence/BIN2 implementation, production runtime (UNKNOWN). PH02 changes are uncommitted in the working tree; no commit or push is claimed by this record.
- **TS-PH02-IDENTITY-SECURITY-02-02** — Acceptance: a separate
  `--reset-owner-password` command exists under its own approval, adds no
  HTTP reset/registration path, and is verified with recorded evidence
  (`BACKEND_ROADMAP.md` closeout, remaining items). Evidence: none yet —
  the command is an approved-direction remaining item, not implemented
  scope claimed here.

### 3.2 Blocked tasks

_None._ No task was Ready/In Progress when an obstacle arose, and no open ADR
was auto-converted to `Blocked` (`README.md` §5). Blocked tasks, when they
exist, are listed here separately with their named blocker and date.

### 3.3 Deferred tasks

_None created._ Deferred requires a documented decision. Note: Bundles are
deferred by ADR-A12 and have **no tasks in the current target architecture**
— no FT/TS/ST IDs are created for them.

### 3.4 Done tasks

_Two._ `TS-PH01-DATABASE-INTEGRITY-02-01` and `TS-PH03-CUSTOMERS-ACCOUNTS-01-01` (source implementation + disposable-DB SQL verification 11/11 on 2026-12-12; live migration and D9 evidence still pending) are marked Done (see §3.1). `Done` requires acceptance met,
required tests actually passing, evidence linked, and decision-register
impact checked (`README.md` §5; Master §7.4/§11). Likewise, Features/Epics/
Phases with no registered open tasks are **not** Done by that absence alone
(see §6): never infer completion from an empty task list or a missing
tracker entry.

## 4. Templates

### 4.1 New task (task row + detail block)

```markdown
| TS-PH##-<EPIC-SLUG>-<FT-NN>-<TS-NN> | <Title> | FT-PH##-<EPIC-SLUG>-<FT-NN> | PH## | — | — | Backlog | <dependencies or —> | <ADR IDs or —> | <risks> | | <YYYY-MM-DD> |

- **Acceptance Criteria:** <observable criteria, linked to Master §5/§2B scope>
- **Evidence:** <none yet — or actual files/commands, result, date, scope>
```

Realistic task example (Master §7 format, consistent with the IDs above):
`TS-PH07-PAYMENTS-CORE-01-01`.

Subtask template — create only when a task is decomposed, Parent = TS ID:

```markdown
| ST-PH##-<EPIC-SLUG>-<FT-NN>-<TS-NN>-<ST-NN> | <Title> | TS-PH##-<EPIC-SLUG>-<FT-NN>-<TS-NN> | PH## | — | — | Backlog | <dependencies or —> | <ADR IDs or —> | <risks> | | <YYYY-MM-DD> |

- **Acceptance Criteria:** <observable criteria within the parent task>
- **Evidence:** <none yet — or actual files/commands, result, date, scope>
```

Realistic subtask example: `ST-PH07-PAYMENTS-CORE-01-01-01`.

Sequence rule: `<FT-NN>` is scoped to the parent Epic, `<TS-NN>` to the
parent Feature, and `<ST-NN>` to the parent Task. Use the next unused number
inside that scope; the same number may appear under a different parent
(identity is the full canonical ID), but within its scope a number once used
is **never reused**, even if the item is removed, cancelled, or Deferred.

### 4.2 New Feature/Epic (only if already in Master §5/§2B)

```markdown
| EP-PH##-<SLUG> | FT-PH##-<EPIC-SLUG>-<FT-NN> | <Title from Master §2B/§5> | #<row> |
```

If the item does not exist in the Master Roadmap, do not add it here; it
first needs a governed Master Roadmap change (§10).

## 5. Statuses and dependencies (summary)

Full definitions: [`README.md`](README.md) §5–§7. Statuses: `Backlog` ·
`Ready` · `In Progress` · `Blocked` · `In Review` · `Done` · `Deferred`.
Dependencies are recorded as `blocks` (must be Done first), `decision`
(open ADR with what it blocks), or `related` (no ordering constraint), always
by ID.

## 6. Progress measurement (summary)

Full rules: [`README.md`](README.md) §6. Weights S=1/M=2/L=3 are assigned at
`Ready`. Phase progress = Done weight ÷ non-Deferred weighted tasks;
`Deferred` is excluded and shown separately; `Blocked` is reported separately
with reasons. **Current v1 position: no task carries a weight yet, so no
percentage is reported for any phase.** Epic/Phase roll-up follows Master
§7.1 (all children Done with evidence) and is recorded in the Master Roadmap,
not declared here. **Empty is not Done:** a Feature with no registered Tasks
is NOT automatically Done; an Epic whose Features have no registered Tasks is
NOT automatically Done; a Phase is NOT automatically Done merely because this
tracker currently contains no open Tasks for it. Missing task decomposition
means tracking is incomplete, not implementation complete — completion
requires explicit scope verification, acceptance criteria, required tests,
evidence, and the Master Roadmap governance process. Never infer completion
from an empty task list or an absent tracker entry.
