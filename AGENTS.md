# KEMRA — Agent Instructions (AGENTS.md)

This file is the single entry point for AI coding agents (and human contributors using them) working in this repository. Agent-specific files (e.g. `CLAUDE.md`) must only point here; this file is authoritative for agent behavior within the limits below.

## 1. Authority order

1. The project owner's explicit instruction for the current task.
2. These agent instructions and the database-protection rules in §4 — nothing in this file may weaken them.
3. `docs/KEMRA_MASTER_ERP_ROADMAP.md` — the central long-term ERP roadmap: target architecture, phases, and the Architecture Decision Register (§8). This is the primary reference for target architecture and decisions.
4. `docs/BACKEND_DATA_MODEL.md` — the detailed data-model reference (tables, constraints, indexes).
5. `docs/BACKEND_ROADMAP.md` — backend implementation history and evidence record, including its §6 agent review rules.
6. `docs/ADMIN_SHOPIFY_ROADMAP.md` — admin-panel reference.
7. READMEs (`README.md`, `backend/README.md`, `backend/Kemra.Api/README.md`) — entry points and run instructions; they defer to the documents above on facts.
8. `project-management/` (`README.md`, `TRACKER.md`, `CHANGELOG.md`) — operational register adopted under Master §7.5; subordinate to items 3–6 above. It records phases, epics, features, tasks, and subtasks, including stable IDs, dependencies, statuses, and evidence pointers, and is never a source for scope, decisions, or verified status.

If instructions, documentation, or code conflict: **state the conflict explicitly and stop to ask the owner — never guess.** Do not silently rewrite historical documentation; record supersession in the Master Roadmap decision register (§8.3) instead.

## 2. Before changing code

- Read this file, then the Master Roadmap section for the relevant phase, then the linked detailed document (`BACKEND_DATA_MODEL.md` for schema, `BACKEND_ROADMAP.md` for backend status, admin roadmap for panel work), then the code you will touch.
- Check `git status` first. **All existing uncommitted changes belong to the project owner** — never reset, stash, checkout, restore, or overwrite them, whether or not they look related to your task. If a file you must edit contains unrelated uncommitted work, preserve it exactly.
- State the files you plan to change and a short plan before editing.
- Work in small, tightly scoped changes. Do not expand the task's scope on your own initiative.
- Before any path rename/move/delete in a *future* approved restructuring: inspect every dependency (imports, scripts, CI paths, documentation links) — never move or delete files merely to improve organization.
- Do not invent answers for open decisions (Master Roadmap ADR-O1…O17), business policy, tax/accounting rules, domains, secrets, or provider choices. Surface them as questions.

## 3. Architecture commitments (do not change unilaterally)

- Stack: C# / ASP.NET Core / SQL Server / Entity Framework Core backend; React + Vite frontend. Do not introduce alternative platforms (e.g. Node/PostgreSQL/Supabase) or microservices without documented justification and explicit owner approval.
- Target architecture is a Modular Monolith (Master Roadmap ADR-A2). Bundles are deferred (ADR-A12): do not add bundle tables, columns, relationships, or tasks.
- Customer identity must remain separate from administrative Identity; guest checkout remains supported; guest orders link only after proof of contact ownership, audited every time (ADR-A3/A4).
- Payments/shipping/discounts follow ADR-A5…A9: multi-provider design, proof ≠ paid, COD paid only on recorded collection, no plaintext provider secrets, shipping price snapshots, server-side discount calculation with atomic idempotent usage.
- Full accounting follows ADR-A10/A11: balanced, immutable posted journal entries; corrections by reversal only; payment ledger and general ledger are separate concepts.

## 4. Database protection (permanent — Master Roadmap §9)

- `KemraDev` is the primary development database and must **never** be treated as disposable: never drop, replace, overwrite, or reset it.
- **No database connections, migrations, seeds, or data writes without explicit, specific owner approval for that operation.** Approval for one operation never carries over. This file grants no such approval.
- Destructive migration/rollback/concurrency/recovery testing uses separate approved test databases only.
- Production stays isolated from development/testing (separate credentials, hosts, data).
- Every database-changing phase requires a documented migration plan, backup/recovery plan, validation queries, and explicit approval *before* execution.

## 5. Git discipline

- **No `git add`, commit, push, reset, stash, or checkout unless the owner explicitly requests that exact operation.** Proposals must name exact files/hunks, staging method, and commit message.
- Never include untracked or unrelated files in a change accidentally; if one file mixes logical tasks, stage per-hunk only under explicit instruction — never modify file contents to make staging easier without approval.
- Preserve the working tree exactly as found apart from your scoped edits.

## 6. Verification after changes

- Run the tests appropriate to the change (frontend: `npm run lint`, `node --test tests/*.test.mjs`, build checks as instructed; backend: `dotnet build` + `dotnet run --project backend/Kemra.Api.Tests`) — in a documentation-only task, do not run builds/tests unnecessarily.
- Review `git diff` and `git status` after editing; confirm pre-existing changes are untouched and nothing was moved, deleted, or renamed.
- Report evidence (actual command output and diffs), separating your changes from pre-existing owner changes. Never claim a database state you did not verify, or a feature exists merely because a roadmap mentions it.
- A phase/task is Done only with tests and verification evidence — code generation alone is never sufficient (Master Roadmap §11).

## 7. Documentation duties

- When an approved decision changes, update the Master Roadmap decision register and impacted sections; keep `BACKEND_DATA_MODEL.md` as the single schema fact source.
- Task status changes are made only in `project-management/TRACKER.md` with a dated `project-management/CHANGELOG.md` entry (`project-management/README.md` §8); a Feature's §2B status changes only through the Master governance above.
- Documentation-only tasks must not touch code, and code tasks must not silently rewrite documentation history.
