import { defaultScope, type ReconControlTotal } from './api';

function isTotal(x: unknown): x is ReconControlTotal {
  if (typeof x !== 'object' || x === null) return false;
  const o = x as Partial<Record<keyof ReconControlTotal, unknown>>;
  return (
    typeof o.module === 'string' &&
    typeof o.objectType === 'string' &&
    typeof o.currency === 'string' &&
    typeof o.count === 'number' &&
    (typeof o.amount === 'string' || typeof o.amount === 'number')
  );
}

/** Parses the control totals the user pasted; returns null when the text is not a non-empty array of figures. */
export function parseTotals(text: string): ReconControlTotal[] | null {
  try {
    const parsed: unknown = JSON.parse(text);
    if (!Array.isArray(parsed) || parsed.length === 0 || !parsed.every(isTotal)) return null;
    return parsed.map((x: ReconControlTotal) => ({
      ...x,
      amount: String(x.amount as string | number),
    }));
  } catch {
    return null;
  }
}

/** The scope in the query string, or the default scope when it is missing or blank. */
export function scopeOf(raw: string | null): string {
  const trimmed = raw?.trim() ?? '';
  return trimmed === '' ? defaultScope : trimmed;
}
