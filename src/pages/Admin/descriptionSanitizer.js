const ALLOWED_TAGS = new Set([
  "p", "br", "strong", "b", "em", "i", "u", "ul", "ol", "li", "h2", "h3", "blockquote",
]);
const DROPPED_TAGS = new Set([
  "script", "style", "iframe", "object", "embed", "link", "meta", "img", "svg", "math",
]);

// Conservative sanitizer for rich-text previews and submitted HTML. The API performs
// authoritative sanitization again before persistence.
export function sanitizeDescriptionHtml(value) {
  const source = String(value || "").trim();
  if (!source || typeof document === "undefined") return "";

  const parsed = new DOMParser().parseFromString(source, "text/html");
  const output = document.createElement("div");

  const append = (node, target) => {
    if (node.nodeType === Node.TEXT_NODE) {
      target.appendChild(document.createTextNode(node.textContent || ""));
      return;
    }
    if (node.nodeType !== Node.ELEMENT_NODE) return;

    const tag = node.tagName.toLowerCase();
    if (DROPPED_TAGS.has(tag)) return;

    if (!ALLOWED_TAGS.has(tag)) {
      Array.from(node.childNodes).forEach((child) => append(child, target));
      return;
    }

    if (tag === "br") {
      target.appendChild(document.createElement("br"));
      return;
    }

    const element = document.createElement(tag === "b" ? "strong" : tag === "i" ? "em" : tag);
    Array.from(node.childNodes).forEach((child) => append(child, element));
    target.appendChild(element);
  };

  Array.from(parsed.body.childNodes).forEach((node) => append(node, output));
  return output.innerHTML.trim();
}

export function descriptionText(value) {
  const source = String(value || "").trim();
  if (!source || typeof document === "undefined") return source;
  const parsed = new DOMParser().parseFromString(source, "text/html");
  return (parsed.body.textContent || "").replace(/\u00a0/g, " ").trim();
}
