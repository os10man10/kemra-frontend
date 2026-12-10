// Shared validation for admin inventory adjustments. The backend accepts a signed
// 32-bit integer quantity, a reason of at most 32 characters, and a note of at most
// 2000 characters; reason "Other" always requires a note.

export const MAX_INVENTORY_QUANTITY = 2147483647;
export const MAX_ADJUSTMENT_NOTE_LENGTH = 2000;

function isValidQuantityText(value) {
  const text = String(value ?? "").trim();
  if (!/^\d+$/.test(text)) return false;
  return Number(text) <= MAX_INVENTORY_QUANTITY;
}

export function validateAdjustmentDraft({ quantityText, reason, note }) {
  if (!isValidQuantityText(quantityText)) {
    return "Quantity must be a whole number between 0 and 2147483647.";
  }
  if (String(note ?? "").length > MAX_ADJUSTMENT_NOTE_LENGTH) {
    return "Note must be 2000 characters or fewer.";
  }
  if (String(reason ?? "").trim() === "Other" && !String(note ?? "").trim()) {
    return "Add a note when the reason is Other.";
  }
  return null;
}

export function validateBulkDraft({ quantityText, reason, note }) {
  if (!isValidQuantityText(quantityText)) {
    return "Every selected row needs a whole quantity between 0 and 2147483647.";
  }
  if (!reason) {
    return "Choose a reason for every selected row.";
  }
  if (String(note ?? "").length > MAX_ADJUSTMENT_NOTE_LENGTH) {
    return "Every selected row needs a note of 2000 characters or fewer.";
  }
  if (String(reason || "").trim() === "Other" && !String(note || "").trim()) {
    return "Add a short note for every row with the reason Other.";
  }
  return null;
}
