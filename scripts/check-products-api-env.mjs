import { resolveProductsApiBaseUrl } from "../src/services/productsApiBaseUrl.js";

const raw = process.env.VITE_API_BASE_URL;
try {
  resolveProductsApiBaseUrl(raw, { prod: true });
} catch (error) {
  console.error(String(error?.message || error));
  process.exit(1);
}
