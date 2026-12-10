// Central money display formatter for the storefront and admin.
// Amounts are already in the store currency by backend convention
// (StoreSettings.DefaultCurrencyCode, default EGP); this module only
// formats for display and never changes values or computations.
// Order-bearing surfaces should pass the order's own currencyCode;
// product/cart surfaces without a currency field rely on the EGP default.

const formatters = new Map();

export function formatMoney(value, currencyCode = "EGP") {
  const amount = Number(value);
  const safeAmount = Number.isFinite(amount) ? amount : 0;
  const currency = currencyCode || "EGP";
  try {
    let formatter = formatters.get(currency);
    if (!formatter) {
      formatter = new Intl.NumberFormat("en-EG", {
        style: "currency",
        currency,
        minimumFractionDigits: 2,
        maximumFractionDigits: 2,
      });
      formatters.set(currency, formatter);
    }
    return formatter.format(safeAmount);
  } catch {
    return `${safeAmount.toFixed(2)} ${currency}`;
  }
}
