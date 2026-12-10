import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";

// The Link/Hide products button is a toggle over the linkingId state:
//   closed (linkingId !== c.id) -> openLinking(c): sets linkingId and
//     fetches the linked products via listCollectionProducts.
//   open (linkingId === c.id)   -> setLinkingId(null): closes the panel
//     locally with NO API request (listCollectionProducts is only
//     reachable through openLinking).
// Opening a different collection keeps the previous behaviour: the
// single linkingId state switches, implicitly closing the prior panel.
// Coverage note: there is no DOM harness in this repo, so the click
// wiring is asserted at source level (the established pattern for page
// tests here); an actual DOM click is NOT verified by this test.
test("collections linking button toggles: close makes no API call, open fetches as before", async () => {
  const page = await readFile(new URL("../src/pages/Admin/AdminCollectionsPage.jsx", import.meta.url), "utf8");

  // Label reflects the same state the handler branches on.
  const button = page.match(/<button type="button" onClick=\{[^}]*\}>\{linkingId === c\.id \? "Hide products" : "Link products"\}<\/button>/);
  assert.ok(button, "toggle button with state-dependent label exists");

  // Open branch: closed -> openLinking(c). Close branch: open ->
  // setLinkingId(null), with no fetch anywhere in that branch.
  const onClick = button[0].match(/onClick=\{([\s\S]*?)\}>\{linkingId/)[1];
  assert.match(onClick, /linkingId === c\.id \? setLinkingId\(null\)/);
  assert.match(onClick, /: openLinking\(c\)\)$/);
  assert.doesNotMatch(onClick.split(":")[0], /listCollectionProducts/, "close branch performs no API request");

  // Open path unchanged: openLinking selects this collection (switching
  // away from any previously open one) and fetches its linked products.
  const openLinking = page.match(/const openLinking = async \(c\) => \{([\s\S]*?)\n  \};/)[1];
  assert.match(openLinking, /setLinkingId\(c\.id\)/);
  assert.match(openLinking, /await listCollectionProducts\(c\.id\)/);

  // Panel visibility stays driven by the same state.
  assert.match(page, /\{linkingId === c\.id && \(/);
});
