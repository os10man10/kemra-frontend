import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { adaptCategory } from "../src/services/products.js";

// Home renders a slider per root department returned by
// getProductCategories(). The department-level ShowOnHome flag (backend
// Category.ShowOnHome, carried through adaptCategory) must gate that list:
//   showOnHome=false  -> department excluded from the home page
//   showOnHome=true   -> included under the existing root/coming-soon rules
//   field absent      -> adaptCategory defaults it to true, so the
//                        department stays included exactly as before
// Coverage note: the Home filter itself is inline in a React effect with
// no DOM harness in this repo, so its wiring is asserted at source level
// (the established pattern in this repo's page tests) while the adapter
// default is asserted behaviourally below.
test("adaptCategory defaults showOnHome to true only when the field is absent", () => {
  assert.equal(adaptCategory({ slug: "a", ShowOnHome: false }).showOnHome, false);
  assert.equal(adaptCategory({ slug: "a", ShowOnHome: true }).showOnHome, true);
  assert.equal(adaptCategory({ slug: "a", showOnHome: false }).showOnHome, false);
  assert.equal(adaptCategory({ slug: "a" }).showOnHome, true, "absent field keeps current behaviour");
});

test("Home department filter requires showOnHome in addition to root and not-coming-soon", async () => {
  const home = await readFile(new URL("../src/pages/Home/Home.jsx", import.meta.url), "utf8");
  assert.match(
    home,
    /\.filter\(\(c\) => c\.parentId == null && !c\.isComingSoon && c\.showOnHome\)/,
    "home sliders only include root departments flagged showOnHome",
  );
});
