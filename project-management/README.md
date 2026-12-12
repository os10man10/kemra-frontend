# KEMRA — Project Management (Stage 5, v1)

**Status of this system:** established 2026-12-10 (Stage 5). Operational task tracking
only. Creating this tracker does **not** complete any Feature, does not change any
verified implementation status, and does not prove any test result.

## 1. Purpose

This folder is the execution task register for the KEMRA Master ERP program
(Full ERP + Full Accounting). It links concrete tasks to the stable phase
structure of the Master Roadmap without duplicating or contradicting it.

| File | Role |
|---|---|
| [`TRACKER.md`](TRACKER.md) | The task register: phases, epics, features, executable tasks, templates, progress rules |
| [`CHANGELOG.md`](CHANGELOG.md) | Dated log of tracker-system changes and task status changes |

## 2. Source of truth and precedence

- [`docs/KEMRA_MASTER_ERP_ROADMAP.md`](../docs/KEMRA_MASTER_ERP_ROADMAP.md) remains the
  sole authority for project scope, architecture decisions (Section 8), phases
  (Sections 2A/5), and verified implementation status (Section 2B).
- This tracker manages **execution tasks only**. It never overrides §2B.
  A §2B status is never copied into the tracker as a completed task status;
  Feature rows in `TRACKER.md` cite their §2B row as a scope reference only.
- Code existence is not verification evidence. A task is Done only with its
  required tests actually passing and evidence recorded (Master §11,
  `AGENTS.md` §6). Scoped evidence (for example no-SQL checks versus tests on a
  separate approved test database) must state its scope exactly.
- Schema facts remain solely in `docs/BACKEND_DATA_MODEL.md`; implementation
  history remains in `docs/BACKEND_ROADMAP.md`. The tracker links to them and
  does not duplicate their content.
- If tracker content ever conflicts with the Master Roadmap, the Master
  Roadmap wins; record the discrepancy and stop — do not silently rewrite
  either document (`AGENTS.md` §1).

## 3. Hierarchy and IDs

```text
Program (Master Roadmap)
└── PH00 … PH15                       Phase — Master §5, official numbering (§2A)
    └── EP-PH##-<SLUG>                 Epic — one cohesive workstream inside a phase
        └── FT-PH##-<EPIC-SLUG>-NN     Feature — exists in Master §5/§2B; no invented features
            └── TS-PH##-<EPIC-SLUG>-<FT-NN>-<TS-NN>   Task — executable unit with acceptance criteria
                └── ST-PH##-<EPIC-SLUG>-<FT-NN>-<TS-NN>-<ST-NN>  Subtask — only when a task is decomposed
```

Rules:

- Phase IDs are zero-padded: `PH00` … `PH15`. (Master §7 shows the example
  `PH7`; in this tracker the canonical written form is `PH07`, meaning the
  same Master Phase 7.)
- Canonical formats and examples (Master §7, consistent with the IDs already
  registered in `TRACKER.md`): `EP-PH07-PAYMENTS-CORE`,
  `FT-PH07-PAYMENTS-CORE-01`, `TS-PH07-PAYMENTS-CORE-01-01`,
  `ST-PH07-PAYMENTS-CORE-01-01-01`.
- Sequence scoping: `<FT-NN>` is scoped to its parent Epic, `<TS-NN>` is
  scoped to its parent Feature, and `<ST-NN>` is scoped to its parent Task.
  The same number may therefore appear under different parents; identity is
  always the full canonical ID. Within its scope, a sequence number once
  used is **never reused**, even if the item is removed, cancelled, or
  Deferred.
- IDs are stable and **never reused or renumbered**. A Deferred or cancelled
  item keeps its ID.
- New Features/Epics must already exist in Master §5/§2B. If a detail is not
  confirmed there, do not create the item — leave it uncreated instead of
  inventing scope.
- Bundles have no tasks at all (deferred by ADR-A12) and must not receive
  FT/TS IDs in the current target architecture.
- Historical IDs in older documents (`ADR-A/O` decisions, `C-01/C-02`,
  `H-01/H-02` evidence scenarios, `SEC/DATA/OPS/…` hardening-batch labels,
  per-batch "Task 1–9", "Stage/Step" session labels) are historical or
  evidence references. They are **not** tracker tasks and must not be reused
  as new FT/TS IDs. They may be cited in Evidence/Related-ADRs fields.

## 4. Task fields

Every TS/ST row carries: **ID · Title · Parent (FT/TS) · Phase · Priority ·
Weight · Status · Dependencies · Acceptance Criteria · Evidence · Related ADRs ·
Risks · Owner · Last Updated**. `Owner` is optional and stays empty until the
project owner assigns it. Priority and Weight are assigned when the task
becomes `Ready` (see §5–§6); until then they remain "—".

## 5. Statuses and transitions

Only these seven statuses are used (Master §7.3):

| Status | Meaning | Entry condition |
|---|---|---|
| `Backlog` | Accepted into the program, not ready to execute | Dependencies unclear, acceptance undefined, or awaiting a decision/approval |
| `Ready` | Ready to start | Dependencies satisfied or explicitly waived by owner; acceptance criteria written; Priority and Weight assigned |
| `In Progress` | Work underway | `Ready` (or `In Review` sent back after failed verification) |
| `Blocked` | Was actionable, now stopped by a named obstacle | Previous status was `Ready`/`In Progress`; blocker named with a concrete reference (decision, approval, external dependency) and date |
| `In Review` | Implementation complete, verification pending | Required tests/evidence not yet accepted |
| `Done` | Complete **with evidence** | All acceptance criteria met; required tests actually passing; evidence linked (files/commands, result, date, scope); decision-register impact checked |
| `Deferred` | Postponed by documented decision | Explicit decision reference recorded; not complete |

Transition rules:

- `Backlog → Ready → In Progress → In Review → Done` is the normal path.
- `Ready`/`In Progress → Blocked` only when execution was otherwise possible
  and a specific documented obstacle appears. The blocker and its reference
  must be recorded in the task's Dependencies/Risks and in `CHANGELOG.md`.
- **An open ADR does not automatically make a task `Blocked`.** While a task
  is not yet actionable it stays `Backlog` with the ADR recorded as a
  dependency. It becomes `Blocked` only once it was Ready/In Progress and the
  decision is the named obstacle.
- **§2B `Needs Verification` is never auto-converted to `In Review`** — in
  particular the live-database migration state (§2B row 2a) stays
  `Needs Verification` in the Master Roadmap and `Backlog` in this tracker
  until an authorized read-only check is separately approved and performed.
- `In Review → In Progress` when verification fails; the failure becomes
  evidence on the task.
- `Deferred` requires a documented decision (for example an ADR). Deferred
  tasks keep their IDs and are excluded from the progress denominator.
- `Done` is never granted for code generation alone and never for a Feature
  merely because its code exists.

## 6. Weights and progress measurement

- Weights are relative effort points, not time estimates: **S = 1, M = 2,
  L = 3**, assigned by expected implementation + verification effort no later
  than `Ready` (Master §7.4). Weights are never retroactively changed to
  inflate progress; recalibration only when this approach itself is revised.
- Phase progress = Σ weights of `Done` tasks ÷ Σ weights of all non-`Deferred`
  weighted tasks in that phase.
- `Deferred` tasks are excluded from the denominator and always shown as a
  separate count. `Blocked` tasks are reported separately with their named
  reasons, alongside counts: % weight Done, blocked count + reasons,
  test-evidence coverage, open decision blockers (Master §7.4).
- Until a task is weighted (`Ready` or later) it contributes to neither
  numerator nor denominator. **In v1 no task is weighted yet, so no progress
  percentage is reported anywhere in this tracker.**
- Roll-up (Master §7.1): an Epic is Done only when all its Features/Tasks are
  `Done` (or `Deferred` by decision) **with evidence**; a Phase is Done only
  when all its Epics are Done with evidence.
- **Empty is not Done:** a Feature with no registered Tasks is NOT
  automatically Done; an Epic whose Features have no registered Tasks is NOT
  automatically Done; and a Phase is NOT automatically Done merely because
  this tracker currently contains no open Tasks for it. Missing task
  decomposition means tracking is incomplete — not that implementation is
  complete. Feature/Epic/Phase completion requires explicit scope
  verification, acceptance criteria, required tests, and evidence, recorded
  through the Master Roadmap governance process (§10/§12); this tracker does
  not declare it. Never infer completion from an empty task list or an
  absent tracker entry.

## 7. Dependencies

- `blocks` — the named task must be `Done` before this task can become
  `Ready`. Dependencies are written as tracker IDs (TS/ST), phase IDs
  (PH##, from Master §5), or decision IDs (ADR-O##).
- `decision` — an open ADR that must be decided before a specific step; cite
  the ADR ID and what it blocks (design closure vs implementation, per §8.2).
- `related` — same workstream, no ordering constraint.
- Phase dependencies from Master §5 are inherited context, not automatic
  task-level blocks. No dependency cycles.

## 8. Updating tasks and evidence

1. On every status change: update the task row, set `Last Updated`, and add a
   `CHANGELOG.md` entry (date, ID, old → new status, evidence reference).
2. Evidence must be actual and scoped: test/check file paths or commands run,
   the result, the date, and the limits of the run (for example non-SQL checks
   only, or SQL checks on a separate approved test database). Never claim a
   database state that was not verified, and never claim live-database state
   from this tracker (Master §9; §2B applies).
3. Database-touching tasks require their own explicit, specific owner
   approval per operation (`AGENTS.md` §4). Approval for one operation never
   carries over.
4. To add a task: copy the template in `TRACKER.md`, take the next unused
   sequence number inside the parent Feature, and start it in `Backlog`
   unless every `Ready` condition is already met. Create subtasks (ST) only
   when a task is genuinely decomposed.
5. When a task's completion changes a Feature's §2B status, the Master
   Roadmap §2B row is updated through its own governed process (§10) — the
   tracker only links to it.

## 9. Relationship to the Master Roadmap — summary

Master Roadmap §7 (Master lines 444–475) defines this scheme; this folder is
its first concrete adoption, created in Stage 5 (2026-12-10) under explicit
owner authorization with a limited scope: three new files, no existing file
modified. Schema facts stay in `BACKEND_DATA_MODEL.md`, implementation
history in `BACKEND_ROADMAP.md`, governance in `AGENTS.md`. This tracker adds
nothing to scope, decisions, or verified status — it only makes execution
work trackable against them.
