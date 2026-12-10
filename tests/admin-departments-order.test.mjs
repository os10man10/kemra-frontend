import test from "node:test";
import assert from "node:assert/strict";
import { createServer } from "vite";
import { tmpdir } from "node:os";
import { join } from "node:path";

let vite;

test.before(async () => {
  vite = await createServer({
    appType: "custom",
    logLevel: "silent",
    cacheDir: join(tmpdir(), "kemra-vite-test-cache"),
    server: { middlewareMode: true },
  });
});

test.after(async () => {
  await vite?.close();
});

// Flat list exactly as the admin API returns it (Position, then Id):
// root A (pos 0), its child A1 (first sibling => pos 0), root B (pos 1).
function departments() {
  return [
    { id: 1, name: "A", slug: "a", parentId: null, position: 0 },
    { id: 3, name: "A1", slug: "a-a1", parentId: 1, position: 0 },
    { id: 2, name: "B", slug: "b", parentId: null, position: 1 },
  ];
}

const rootsOf = (list) => list.filter((d) => d.parentId == null);

test("moving root B up swaps only A and B; child A1 keeps parent, slot, object and position", async () => {
  const { moveRoot } = await vite.ssrLoadModule("/src/services/adminDepartments.js");
  const list = departments();
  const result = moveRoot(list, 2, -1);

  assert.ok(result, "B has a root neighbour above");
  assert.deepEqual(rootsOf(result.departments).map((d) => d.id), [2, 1], "B is now before A");

  const byId = Object.fromEntries(result.departments.map((d) => [d.id, d]));
  assert.equal(byId[2].position, 0, "B took A's old position value");
  assert.equal(byId[1].position, 1, "A took B's old position value");
  assert.equal(byId[1].parentId, null);
  assert.equal(byId[1].slug, "a", "A slug untouched");
  assert.equal(byId[2].slug, "b", "B slug untouched");

  // The child is completely untouched: same object, same parent, same position.
  assert.equal(byId[3], list[1], "A1 object identity preserved (never rebuilt or renumbered)");
  assert.equal(byId[3].parentId, 1, "A1 still belongs to A");
  assert.equal(byId[3].position, 0, "A1 position unchanged");

  // Only the two swapped roots are reported for persistence.
  assert.deepEqual(result.changed.map((d) => d.id).sort((x, y) => x - y), [1, 2]);
  assert.ok(!result.changed.some((d) => d.id === 3), "child is never persisted by a root move");

  // The flat list's global order (Position, then Id) also puts B before A now.
  const globallyOrdered = [...result.departments].sort((x, y) => x.position - y.position || x.id - y.id);
  assert.ok(globallyOrdered.findIndex((d) => d.id === 2) < globallyOrdered.findIndex((d) => d.id === 1));
});

test("root move boundaries are based on roots, not on the flat list length", async () => {
  const { moveRoot } = await vite.ssrLoadModule("/src/services/adminDepartments.js");
  const list = departments();

  assert.equal(moveRoot(list, 1, -1), null, "first root cannot move up");
  assert.equal(moveRoot(list, 2, 1), null, "last root cannot move down even though a child row follows it in the flat list");
  assert.equal(moveRoot(list, 3, -1), null, "a child id is not a root and cannot be moved as one");
  assert.equal(moveRoot(list, 999, 1), null, "unknown id is a no-op");

  const down = moveRoot(list, 1, 1);
  assert.ok(down);
  assert.deepEqual(rootsOf(down.departments).map((d) => d.id), [2, 1], "moving A down mirrors moving B up");
  assert.equal(down.departments.find((d) => d.id === 3), list[1], "A1 still untouched when A moves down");
});

// --- Equal-Position handling and sequential-save compensation ---
// Scope note: these tests exercise the pure service helpers with an
// injected fake saveOne. Page wiring (buttons, disabled state, load()
// integration and the rendered error message) has no DOM harness in
// this repo and is NOT covered here.

test("tied root positions are renumbered roots-only so order survives a Position-then-Id reload", async () => {
  const { moveRoot } = await vite.ssrLoadModule("/src/services/adminDepartments.js");
  const child = { id: 3, name: "A1", slug: "a-a1", parentId: 1, position: 0 };
  const list = [
    child,
    { id: 1, name: "A", slug: "a", parentId: null, position: 5 },
    { id: 2, name: "B", slug: "b", parentId: null, position: 5 },
  ];
  const result = moveRoot(list, 2, -1);

  assert.ok(result);
  assert.deepEqual(rootsOf(result.departments).map((d) => d.id), [2, 1], "B before A locally");
  const byId = Object.fromEntries(result.departments.map((d) => [d.id, d]));
  assert.equal(byId[2].position, 0, "roots renumbered in new order (B first)");
  assert.equal(byId[1].position, 1, "roots renumbered in new order (A second)");
  assert.equal(byId[3], child, "child object, parent and position untouched");
  assert.equal(byId[3].parentId, 1);
  assert.deepEqual(result.changed.map((d) => d.id).sort((x, y) => x - y), [1, 2], "both tied roots reported changed");

  // Simulated reload: the API sorts by Position then Id.
  const reloaded = [...result.departments].sort((x, y) => x.position - y.position || x.id - y.id);
  assert.deepEqual(rootsOf(reloaded).map((d) => d.id), [2, 1], "B still before A after reload");
});

test("distinct non-contiguous positions keep the plain value swap (no renumbering)", async () => {
  const { moveRoot } = await vite.ssrLoadModule("/src/services/adminDepartments.js");
  const list = [
    { id: 1, name: "A", slug: "a", parentId: null, position: 10 },
    { id: 2, name: "B", slug: "b", parentId: null, position: 30 },
  ];
  const result = moveRoot(list, 2, -1);
  const byId = Object.fromEntries(result.departments.map((d) => [d.id, d]));
  assert.equal(byId[2].position, 10, "B takes A's exact old value");
  assert.equal(byId[1].position, 30, "A takes B's exact old value");
  assert.deepEqual(result.changed.map((d) => d.id).sort((x, y) => x - y), [1, 2]);
});

test("tie renumbering reports only roots whose position actually changed", async () => {
  const { moveRoot } = await vite.ssrLoadModule("/src/services/adminDepartments.js");
  const child = { id: 3, name: "A1", slug: "a-a1", parentId: 1, position: 7 };
  const a = { id: 1, name: "A", slug: "a", parentId: null, position: 1 };
  const c = { id: 4, name: "C", slug: "c", parentId: null, position: 2 };
  const list = [a, { id: 2, name: "B", slug: "b", parentId: null, position: 1 }, c, child];

  const result = moveRoot(list, 2, -1);
  assert.deepEqual(rootsOf(result.departments).map((d) => d.id), [2, 1, 4]);
  assert.deepEqual(result.changed.map((d) => d.id), [2], "only B's numeric position changed (A stays 1, C stays 2)");
  assert.equal(result.departments.find((d) => d.id === 1), a, "unchanged root keeps its object");
  assert.equal(result.departments.find((d) => d.id === 4), c, "unchanged root keeps its object");
  assert.equal(result.departments.find((d) => d.id === 3), child, "child untouched");

  const allTied = [
    { id: 1, name: "A", slug: "a", parentId: null, position: 5 },
    { id: 2, name: "B", slug: "b", parentId: null, position: 5 },
    { id: 4, name: "C", slug: "c", parentId: null, position: 5 },
    child,
  ];
  const renumbered = moveRoot(allTied, 2, -1);
  assert.deepEqual(renumbered.changed.map((d) => d.id).sort((x, y) => x - y), [1, 2, 4], "every root renumbered is reported");
  assert.equal(renumbered.departments.find((d) => d.id === 3), child, "child untouched in full renumber");
});

test("saveChangedRoots saves sequentially and reports success without compensation", async () => {
  const { moveRoot, saveChangedRoots } = await vite.ssrLoadModule("/src/services/adminDepartments.js");
  const list = departments();
  const { changed } = moveRoot(list, 2, -1);
  const originalsById = new Map(list.map((d) => [d.id, d]));
  const calls = [];
  const outcome = await saveChangedRoots(changed, originalsById, async (d) => { calls.push(d.id); });

  assert.equal(outcome.ok, true);
  assert.deepEqual(calls, changed.map((d) => d.id), "saved in changed order, nothing else");
});

test("saveChangedRoots compensates the already-saved root when the second save fails", async () => {
  const { moveRoot, saveChangedRoots } = await vite.ssrLoadModule("/src/services/adminDepartments.js");
  const list = departments();
  const { changed } = moveRoot(list, 2, -1);
  const originalsById = new Map(list.map((d) => [d.id, d]));
  const calls = [];
  let attempt = 0;
  const outcome = await saveChangedRoots(changed, originalsById, async (d) => {
    calls.push(d);
    attempt += 1;
    if (attempt === 2) throw new Error("second save failed");
  });

  assert.equal(outcome.ok, false);
  assert.equal(outcome.error.message, "second save failed");
  assert.equal(outcome.compensationFailed, false);
  assert.equal(calls.length, 3, "two saves attempted, then one compensation");
  // changed is [new B, new A]: B was saved first, A failed, so the
  // compensation re-saves B's original object (list[2]).
  assert.equal(calls[2], list[2], "compensation re-saves the first-saved root's original object");
});

test("saveChangedRoots reports compensationFailed when the rollback save also fails", async () => {
  const { moveRoot, saveChangedRoots } = await vite.ssrLoadModule("/src/services/adminDepartments.js");
  const list = departments();
  const { changed } = moveRoot(list, 2, -1);
  const originalsById = new Map(list.map((d) => [d.id, d]));
  let attempt = 0;
  const outcome = await saveChangedRoots(changed, originalsById, async () => {
    attempt += 1;
    if (attempt >= 2) throw new Error(attempt === 2 ? "second save failed" : "compensation failed");
  });

  assert.equal(outcome.ok, false);
  assert.equal(outcome.error.message, "second save failed");
  assert.equal(outcome.compensationFailed, true, "caller must surface a possible partial save");
});
