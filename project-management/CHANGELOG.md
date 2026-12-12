# KEMRA — Project Management Changelog

Dated log of changes to this tracker system. Task status changes are recorded
here together with their evidence reference (`README.md` §8). Entries are
append-only; corrections are new entries, never edits to history.

## 2026-12-10 — Stage 5 v1: tracker system established

- **Created:** `project-management/README.md`, `project-management/TRACKER.md`,
  `project-management/CHANGELOG.md` (this file) — the only files created in
  this stage. No existing file was modified, moved, renamed, or deleted; no
  code, tests, configuration, `.github`, database, migration, or runtime was
  touched, and no application or test was run.
- **Basis:** Master Roadmap §7 task-management scheme (Master lines 444–475),
  adopted under explicit Stage 5 execution authorization (limited scope).
  Phase/epic/feature inventory is taken from Master §5 and §2B only; no new
  scope, Features, or decisions were invented.
- **IDs created in v1:**
  - `PH00`–`PH15` (16 phases; zero-padded form of the Master example `PH7` → `PH07`)
  - 16 Epics: `EP-PH00-ARCHITECTURE-DATA-MODEL`, `EP-PH01-DATABASE-INTEGRITY`,
    `EP-PH02-IDENTITY-SECURITY`, `EP-PH03-CUSTOMERS-ACCOUNTS`,
    `EP-PH04-CATALOG-MANAGEMENT`, `EP-PH05-MULTI-WAREHOUSE-INVENTORY`,
    `EP-PH06-ORDERS-LIFECYCLE`, `EP-PH07-PAYMENTS-CORE`,
    `EP-PH08-SHIPPING-LOGISTICS`, `EP-PH09-DISCOUNTS-CAMPAIGNS`,
    `EP-PH10-PROCUREMENT-SUPPLIERS`, `EP-PH11-ACCOUNTING-GL`,
    `EP-PH12-FINANCIAL-REPORTS-BI`, `EP-PH13-AUDIT-NOTIFICATIONS-OUTBOX`,
    `EP-PH14-EXTERNAL-INTEGRATIONS`, `EP-PH15-PRODUCTION-READINESS`
  - 22 Features mirroring the §2B inventoried items (rows #1–#21 incl. #2a),
    numbered sequentially inside each Epic (see `TRACKER.md` §2)
  - 3 Tasks, all `Backlog`, unweighted (Priority/Weight assigned at `Ready`):
    `TS-PH01-DATABASE-INTEGRITY-02-01` (authorized read-only live migration
    check — §2B row 2a; not `In Review`, not `Blocked`),
    `TS-PH02-IDENTITY-SECURITY-02-01` (real-CLI TTY drill — §2B row 4),
    `TS-PH02-IDENTITY-SECURITY-02-02` (password-reset command, separate
    approval)
  - 0 Subtasks (none justified yet)
- **Explicit non-effects:** creating this tracker does not complete any
  Feature or Epic, does not change any Master §2B status (including
  row 2a = **Needs Verification**), does not prove any test result, and
  assigns no progress percentage (no weighted tasks exist yet). Bundles
  remain deferred without tasks (ADR-A12).
- **Verification at creation:** preflight `git status`/`git diff` reviewed
  (pre-existing owner changes preserved untouched); the three new files
  re-read in full after creation; internal links and IDs cross-checked;
  `git diff --check` run (see Stage 5 report). No Git staging, commit, or
  push performed.

## 2026-12-11 — FT-PH02-IDENTITY-SECURITY-01/03 + FT-PH01-DATABASE-INTEGRITY-02: Batch A implemented (code complete; drill pending)

- What changed: Batch A integrated implementation in working tree — Session/Logout
  opened to authenticated admins, transactional fail-closed audit writers for the six
  lifecycle events, Admin Users UI (route/service/page), disabled-account tests T1–T5,
  dedicated #14 migration applier (disabled by default). Separately, the authorized
  read-only live inspection verified KemraDev at exactly the 13 tracked migrations.
- Evidence: targeted suites executed and passed 2026-12-11 (`admin-auth-endpoints`,
  `admin-owner-session`, `admin-permission-matrix`, `admin-g4-migration14-runner`,
  `admin-g4-migration15-runner`, `admin-kemra-http-e2e`; frontend 71 tests, eslint
  clean on new files). No database was contacted by the implementation tests
  (in-memory stores/EF InMemory), no migration applied, no Git staging/commit.
- Master Roadmap impact: §2B #2a → Done — Verified; #5/#18 remaining-work narrowed
  (see Master §12 2026-12-11 Batch A row). Disposable drill and KemraDev application
  remain pending separate approvals; Batch A is NOT Done until drill evidence exists.

## 2026-12-11 — TS-PH01-DATABASE-INTEGRITY-02-01: Backlog → Done (live history verified; Batch A drill evidence recorded)

- What changed: the authorized read-only live migration-history check was performed
  (KemraDev = exactly the 13 tracked migrations, ProductVersion 10.0.15) and the task
  is closed Done with evidence; Master §2B row 2a moved to Done — Verified. The
  separately authorized one-time disposable drill on
  `Kemra_Phase1_Disposable_20261210_PH01A001` (LocalDB `(localdb)\KEMRA-P1-Verify`,
  DB_ID 13) then applied all 15 migrations via the suite and passed 7/7 SQL
  lifecycle/audit/rollback checks; that database is now preserved evidence, not
  reusable for reruns without fresh approved provisioning.
- Evidence: `dotnet run --project backend/Kemra.Api.Tests -- --suite admin-sql-lifecycle`
  exit 0 (2026-12-11 17:55 +02:00); raw logs `%TEMP%\kemra-drill-stdout.log` /
  `kemra-drill-stderr.log`; post-run read-only verification (history=15, 31 tables,
  six audit events ×1). KemraDev was not modified (still 13 applied).
- Master Roadmap impact: §2B #2a Done — Verified; #2/#18 evidence updated; no phase
  order or decision changed.

## 2026-12-12 — Security remediation rounds verified on SQL Server temp DBs (system change)

- What changed: FallbackPolicy deny-by-default with explicit public AllowAnonymous; discount validation
  genericized + rate-limited; payment-reversal reason gate with transactional audit; transactional audit
  attribution for discount/inventory/product/order writes (session actor only); Testing-only Data Protection
  smoke bypass; last-Owner concurrency closed with shared sp_getapplock + fresh DB count (Serializable alone
  was live-proven insufficient); stamp rotation on enable/set-roles/revoke and rotate-first logout.
- Evidence: `admin-sql-owner-race` PASS x2 on `Kemra_Phase1_Disposable_20261211_SEC2601A` DB_ID 14
  (successes=1, survivor=1, both races); `admin-sql-lifecycle`, `phase2-final`, `banner-integration-sql`,
  `disposable-owner-csrf`, Path-A suites on `Kemra_Phase1_MSSQLSrv_20261211_SEC2605E` DB_ID 11 PASS;
  default-run stale-expectation failures from prior rounds remain documented (not hidden).
- Master Roadmap impact: §2B #5/#18 evidence narrowed (audit writers now cover catalog/order/inventory
  money writes, not only lifecycle); no status row changed by this entry alone.

## 2026-12-12 — C12 foundation+lifecycle source integration verified (system change)

- What changed: verified merged #14+#15 source state (snapshot body identical to Designer#15; Designer#14
  prep-only) and added the snapshot-consistency regression to `FoundationPrepModelChecks`. No production
  code change was required; no database was accessed in this verification.
- Evidence: `dotnet build backend/Kemra.Api.Tests` exit 0; default run FoundationPrep checks PASS
  including new "C12 snapshot consistency" check (2026-12-12).
- Master Roadmap impact: §2B #1/#2 evidence text reconciled (30 tables / 15 migrations; KemraDev live
  state row 2a updated to 15 applied per prior authorized verification).

## 2026-12-12 — TS-PH03-CUSTOMERS-ACCOUNTS-01-01: Batch 1 party master data implemented in source (system change)

- What changed and why: implemented the owner-approved Batch 1 scope end-to-end in source —
  `Customers`/`CustomerContacts`/`CustomerAddresses`/`ContactChallenges` (VerifyContact only,
  four-eyes), `Suppliers`/`SupplierContacts`/`SupplierAddresses`, nullable `Orders.CustomerId`,
  customers/suppliers admin APIs (`customers.*`/`suppliers.*`, 16-permission catalog), fail-closed
  party audit, backend-backed Customers page (order-derived page replaced) + new Suppliers admin.
  Guest-order linking execution, `GuestOrderLinks`, and customer social authentication explicitly
  deferred. No database was accessed; migration source `20261212104727_AddBatch1PartyMasterData`
  was generated without a DB connection and is NOT applied anywhere (D9 collation gate pending).
- Evidence: `dotnet build` (Api + Tests) exit 0; `party-model`/`party-endpoints` suites and
  frontend `admin-customers`/`admin-suppliers`/`admin-users` tests executed without database
  access (see implementation report for exact results); gated `party-sql` suite added, NOT executed.
- Master Roadmap impact: §2B #6 and #15 Not Started → Partially Done; #2/#5 count text updated
  (37 tables / 16 source migrations / 16 permissions in source). No live-DB claim changed.

## 2026-12-12 — TS-PH03-CUSTOMERS-ACCOUNTS-01-01: Batch 1 isolated SQL verification completed (system change)

- What changed and why: executed the dedicated `party-sql` suite against the isolated disposable
  database `KemraBatch1Verification_20261212` on `DESKTOP-OJ3U2B4` (DB_ID 12), created and migrated
  (all 16 migrations, ending `20261212104727_AddBatch1PartyMasterData`) under separate explicit
  authorization for this verification only. Two test-harness-only corrections in
  `PartySqlEndpointChecks.cs` were required first: ETag JSON property parsing corrected to `eTag`,
  and the replay-audit query changed to a SQL-translatable server-side filter followed by narrow
  in-memory content inspection. No application-code modifications were needed for these corrections.
- Evidence: `party-sql` **11 passed / 0 failed / 0 skipped**, exit code 0; backend test-project build
  succeeded with 0 errors; all five previously blocked scenarios reached and passed their complete
  downstream assertions. The disposable database is retained intact for review.
- Master Roadmap impact: none to statuses — §2B #6 and #15 remain **Partially Done**, and Batch 1 is
  **not** formally closed. This evidence does not authorize or prove migration compatibility with
  `KemraDev` or production (neither was accessed or migrated); D9 collation, concurrency proof, and
  audit-failure rollback proof remain open gates.

## 2026-12-12 — D9 collation architecture decision recorded (documentation only)

- What changed and why: recorded the owner-approved D9 policy in Master §8.1 ADR-O11 (with a
  consistent §8.2 pointer, PH00 decision-row note, and Backend Roadmap/Data Model status notes).
  Email remains a contact attribute under a stable `CustomerId` (never the identity); comparison is
  case-insensitive via authoritative application normalization with display values preserved, no
  dot/plus stripping, no accent folding (accent-only-distinct emails remain distinct), and no
  unapproved Unicode normalization. Selected strategy (proposed architecture, NOT implemented):
  narrowly scoped deterministic `Latin1_General_BIN2` on `CustomerContacts.NormalizedValue` and
  `ContactChallenges.DestinationNormalized` via a future separately authorized migration; all other
  columns and existing databases keep their inherited collation and are unchanged. Supplier Code
  needs no special collation (application-uppercased ASCII).
- Evidence: source/migration inspection this date (no `UseCollation`/`HasCollation` anywhere;
  application normalization sites and ordinal challenge binding verified in code). No database was
  accessed: actual collations of the disposable DB, `KemraDev`, and production remain UNKNOWN and
  require separately authorized read-only evidence before any live schema freeze or migration.
- Master Roadmap impact: ADR-O11 decision text finalized as above; no status rows changed
  (§2B #6/#15 remain Partially Done; Batch 1 not declared formally closed by this entry).

## 2026-12-12 — TS-PH03-CUSTOMERS-ACCOUNTS-01-01: Batch 1 formal source-implementation closure recorded (system change)

- What changed and why: recorded formal closure of Batch 1 as a completed source implementation,
  following the Final Closure Readiness Review verdict **READY WITH EXPLICIT DEFERRED GATES**.
  Closure basis is previously captured evidence only (not re-executed for closure): isolated
  disposable-database `party-sql` 11/11 PASS (exit 0) on
  `KemraBatch1Verification_20261212` with all 16 migrations applied there only; backend build
  0 errors; frontend tests 80/80 previously captured. No application-code changes were required
  for the two test-harness corrections (`eTag` parsing; translatable replay-audit query).
- Evidence: Final Closure Readiness Review (read-only consolidation, this date) + the captured
  `party-sql`/build reports cited in the preceding entry. Disposable database retained intact.
- Master Roadmap impact: §2B #6/#15 remain **Partially Done**; Batch 1 is recorded
  **CLOSED — SOURCE IMPLEMENTATION COMPLETE** with deferred gates explicitly preserved: D9 BIN2
  implementation and per-database collation evidence (UNKNOWN), concurrency and audit-failure
  rollback proof (NOT VERIFIED), live migration (NOT AUTHORIZED), Git staging/commit (NOT
  AUTHORIZED by this entry).

## 2026-12-12 — PH02 identity completion implemented in source (system change)

- What changed and why: implemented the remaining authorized PH02 scope in one pass — additive
  session response (`roles`/`permissions`, catalog-filtered, Owner = full catalog) with frontend
  permission-aware guards/navigation (backend remains authoritative); Owner-only employee password
  reset endpoint + lifecycle operation (stamp rotation, lockout clear, fail-closed audit, no
  passwords/hashes in payloads; employees have no self-service change/reset route); login
  success/failure and logout audit events (fail-closed on success); fail-closed audit writers for
  banner/media/store-settings mutations. Category/collection audit expansion, step-up
  authentication triggers/mechanism, and the ADR-O14 lockout-DoS enhancement remain deferred
  owner decisions (see Master §8.2). Customer accounts/recovery/social auth are NOT implemented —
  no customer authentication subsystem exists in Batch 1 scope (Batch 6 dependency recorded).
- Evidence: backend build exit 0; `party-model` 12/12, `party-endpoints` 16/16 (incl. new PH02
  session/reset contract checks), `admin-auth-endpoints` suite incl. new reset service check;
  frontend tests and build per implementation report. SQL-backed verification of the new
  reset/audit paths remains pending separate disposable-database authorization.
- Master Roadmap impact: §2B #5 evidence updated (remains Partially Done pending commit and the
  deferred items above); no other status changed.

## 2026-12-12 — PH02 formal closure recorded: IMPLEMENTED WITH EXPLICIT DEFERRED GATES (system change)

- What changed and why: recorded formal PH02 source-implementation closure following the
  independent read-only PH02 audit (verdict READY WITH EXPLICIT DEFERRED GATES). Implemented in
  source: additive session response (roles/permissions, catalog-filtered) with frontend
  permission-aware guards/navigation; Owner-only employee password reset (stamp rotation,
  lockout clear, fail-closed audit) with no employee self-service change/recovery route;
  login success/failure and logout auditing; fail-closed audit writers for banner, media, and
  store-settings mutations. Category/collection audit conversion, step-up authentication,
  ADR-O14 lockout-DoS enhancement, and ADR-O10 retention remain open owner/Phase-13 items.
  Customer authentication and password recovery are NOT implemented (no customer auth subsystem
  exists; Batch 6 / ADR-O17 dependency recorded).
- Evidence: previously captured implementation-pass results only (not re-executed for closure) —
  backend build 0 errors; party-model 12/12; party-endpoints 16/16; admin-auth-endpoints 29/29;
  frontend tests 81/81 + production build PASS; session-state check PASS; lint 8 pre-existing
  errors unchanged. SQL-backed verification of the new reset/audit paths remains pending
  separate disposable-database authorization; concurrency and audit-failure rollback remain
  NOT VERIFIED.
- Master Roadmap impact: §2B #5 evidence updated; status remains **Partially Done**. PH02 changes
  are uncommitted in the working tree — this entry claims no commit or push, and production
  runtime remains UNKNOWN / OWNER ACTION REQUIRED.

## 2026-12-12 — PH02 SQL verification completed (system change)

- What changed and why: authorized SQL-backed verification of the PH02 reset/audit paths
  completed on 2026-12-12. This entry supersedes the earlier pending-verification wording in
  the two preceding PH02 entries (2026-12-12), which remain unchanged as historical records.
- Evidence: `ph02-sql` — 10 passed / 0 failed / 0 skipped, on the exact authorized disposable
  database `KemraPH02Verification_20261212` (DB_ID 13). Database retained; test fixtures
  cleaned. No live database was touched.
- Master Roadmap impact: §2B #5 evidence updated by D1 correction; status remains
  **Partially Done** with all other deferred gates unchanged.

## Entry template

```markdown
## YYYY-MM-DD — <ID(s)>: <old status> → <new status> (or system change)

- What changed and why (decision/approval reference where applicable).
- Evidence: <files/commands, result, date, scope>.
- Master Roadmap impact: <§2B row / §8 decision checked, or "none">.
```
