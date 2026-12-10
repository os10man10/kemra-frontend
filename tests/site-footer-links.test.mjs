import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";

// Footer "Explore" links list the departments returned by
// getProductCategories(). Those items carry no homeEnabled field (that
// flag belongs to marketing Collections, which the footer never loads),
// so the previous homeEnabled ternary always fell through to the
// category route and its /#slug branch could never render. The link is
// now unconditionally /category/:slug — the behaviour every footer link
// already took in practice.
// Coverage note: there is no DOM harness in this repo and the links
// render from effect-fetched state, so the wiring is asserted at source
// level (the established pattern for page tests here); an actual DOM
// render/click is NOT verified by this test.
test("footer Explore links always target /category/:slug with no homeEnabled branch", async () => {
  const footer = await readFile(new URL("../src/components/SiteFooter.jsx", import.meta.url), "utf8");

  assert.match(
    footer,
    /<Link key=\{collection\.slug\} to=\{`\/category\/\$\{collection\.slug\}`\}>/,
    "explore link is unconditionally the category route",
  );
  assert.doesNotMatch(footer, /homeEnabled/, "dead homeEnabled branch removed");
  assert.doesNotMatch(footer, /\/\/#\$\{collection\.slug\}/, "no home-anchor link remains");

  // Data source unchanged: departments still come from getProductCategories.
  assert.match(footer, /getProductCategories\(\{ signal: c\.signal \}\)/);
});
