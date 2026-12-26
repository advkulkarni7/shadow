export type FieldState = 'same' | 'different' | 'ignored' | 'legacy only' | 'modern only';

export interface ReceiptField {
  field: string;
  legacy?: string;
  modern?: string;
  state: FieldState;
}

export function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** A JSON value as the viewer shows it: strings without quotes, everything else as JSON. */
export function jsonText(value: unknown): string {
  return typeof value === 'string' ? value : JSON.stringify(value);
}

/**
 * Compares two receipts field by field. Fields named in `ignored` are marked as ignored, never
 * as different. Only two JSON objects can be compared; when either side has no JSON object
 * (a lost reply, or an empty or invalid body, which the report stores as null) this returns
 * null and the view shows each side's raw reply instead.
 */
export function compareReceipts(
  legacy: unknown,
  modern: unknown,
  ignored: readonly string[],
): ReceiptField[] | null {
  if (!isObject(legacy) || !isObject(modern)) return null;
  const fields = [...new Set([...Object.keys(legacy), ...Object.keys(modern)])];
  return fields.map((field) => {
    const inLegacy = field in legacy;
    const inModern = field in modern;
    const left = inLegacy ? jsonText(legacy[field]) : undefined;
    const right = inModern ? jsonText(modern[field]) : undefined;
    const state: FieldState = !inModern
      ? 'legacy only'
      : !inLegacy
        ? 'modern only'
        : ignored.includes(field)
          ? 'ignored'
          : left === right
            ? 'same'
            : 'different';
    return { field, legacy: left, modern: right, state };
  });
}
