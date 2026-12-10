import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { formatMoney } from "../src/money.js";

// Central display formatter: Intl.NumberFormat("en-EG", currency) with
// two fraction digits; EGP is the store default. Invalid amounts render
// as zero and an ill-formed currency code falls back to a plain suffix,
// so display code never throws on bad data. Values/computation are
// untouched everywhere this is used.
test("formatMoney defaults to EGP with two fraction digits", () => {
  assert.match(formatMoney(1234.5), /EGP/);
  assert.match(formatMoney(1234.5), /1,234\.50/);
  assert.match(formatMoney("99.9"), /99\.90/);
  assert.match(formatMoney(0), /0\.00/);
});

test("formatMoney honors an explicit currency code and handles invalid input safely", () => {
  // Intl renders USD with its $ symbol (not the ISO code text); the
  // explicit currency is still honored instead of the EGP default.
  assert.match(formatMoney(5, "USD"), /\$5\.00/);
  assert.doesNotMatch(formatMoney(5, "USD"), /EGP/);
  assert.match(formatMoney(-5), /5\.00/, "negative amount keeps its magnitude digits");
  assert.match(formatMoney(Number.NaN), /0\.00/);
  assert.match(formatMoney(undefined), /0\.00/);
  assert.match(formatMoney("not-a-number"), /0\.00/);
  assert.equal(formatMoney(5, "!!"), "5.00 !!", "ill-formed currency falls back without throwing");
});

// Wiring: the nine audited surfaces must render through formatMoney and
// no longer hand-prefix prices with "$". There is no DOM harness in
// this repo, so wiring is asserted at source level (the established
// pattern for page tests here); an actual rendered page is NOT verified.
test("all audited price surfaces use formatMoney and no $-prefixed price formatting remains", async () => {
  const surfaces = [
    "../src/components/slideProducts/Product.jsx",
    "../src/pages/productDetails/productDetails.jsx",
    "../src/components/header/TopHeader.jsx",
    "../src/pages/CartPage.jsx",
    "../src/pages/CheckoutPage.jsx",
    "../src/pages/Admin/AdminOrdersPage.jsx",
    "../src/pages/Admin/AdminProductsWorkspace.jsx",
    "../src/pages/Admin/AdminCustomersPage.jsx",
    "../src/pages/Admin/AdminAnalyticsPage.jsx",
  ];
  for (const relative of surfaces) {
    const source = await readFile(new URL(relative, import.meta.url), "utf8");
    assert.match(source, /formatMoney\(/, `${relative} uses formatMoney`);
    assert.doesNotMatch(source, /toFixed\(2\)/, `${relative} has no leftover toFixed(2) price formatting`);
  }

  // Order-bearing surfaces pass the order's real currencyCode.
  const orders = await readFile(new URL("../src/pages/Admin/AdminOrdersPage.jsx", import.meta.url), "utf8");
  assert.match(orders, /formatMoney\(order\.total, order\.currencyCode\)/);
  const checkout = await readFile(new URL("../src/pages/CheckoutPage.jsx", import.meta.url), "utf8");
  assert.match(checkout, /formatMoney\(confirmationTotal, demoOrder\?\.currencyCode\)/);

  // The duplicated local money() helpers are gone from both report pages.
  for (const relative of ["../src/pages/Admin/AdminCustomersPage.jsx", "../src/pages/Admin/AdminAnalyticsPage.jsx"]) {
    const source = await readFile(new URL(relative, import.meta.url), "utf8");
    assert.doesNotMatch(source, /const money =/, `${relative} local money() helper removed`);
  }
});
