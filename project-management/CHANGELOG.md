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

## Entry template

```markdown
## YYYY-MM-DD — <ID(s)>: <old status> → <new status> (or system change)

- What changed and why (decision/approval reference where applicable).
- Evidence: <files/commands, result, date, scope>.
- Master Roadmap impact: <§2B row / §8 decision checked, or "none">.
```
