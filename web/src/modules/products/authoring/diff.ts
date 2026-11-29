import type { Json, JsonObject } from './pointer';

export type DiffClass = 'ADDED' | 'REMOVED' | 'CHANGED';

export interface DiffEntry {
  area: string;
  class: DiffClass;
  /** Readable path, an item of a coded list is written `/elements[CODE]/property`. */
  path: string;
  code?: string;
  before?: string;
  after?: string;
}

const isObject = (v: Json | undefined): v is JsonObject =>
  v !== null && typeof v === 'object' && !Array.isArray(v);

const codeOf = (v: Json): string | null =>
  isObject(v) && typeof v.code === 'string' ? v.code : null;

const show = (v: Json | undefined): string => JSON.stringify(v);

function byCode(items: Json[]): Map<string, Json> {
  const map = new Map<string, Json>();
  for (const item of items) {
    const code = codeOf(item);
    if (code !== null) map.set(code, item);
  }
  return map;
}

function walk(
  area: string,
  path: string,
  code: string | undefined,
  a: Json | undefined,
  b: Json | undefined,
  out: DiffEntry[],
): void {
  if (JSON.stringify(a) === JSON.stringify(b)) return;
  const at = { area, path, ...(code ? { code } : {}) };
  if (a === undefined) {
    out.push({ ...at, class: 'ADDED', after: show(b) });
  } else if (b === undefined) {
    out.push({ ...at, class: 'REMOVED', before: show(a) });
  } else if (isObject(a) && isObject(b)) {
    for (const key of new Set([...Object.keys(a), ...Object.keys(b)])) {
      walk(area, `${path}/${key}`, code, a[key], b[key], out);
    }
  } else if (Array.isArray(a) && Array.isArray(b)) {
    const coded = a.concat(b).every((x) => codeOf(x) !== null);
    if (coded) {
      const before = byCode(a);
      const after = byCode(b);
      for (const c of new Set([...before.keys(), ...after.keys()])) {
        walk(area, `${path}[${c}]`, c, before.get(c), after.get(c), out);
      }
    } else {
      out.push({ ...at, class: 'CHANGED', before: show(a), after: show(b) });
    }
  } else {
    out.push({ ...at, class: 'CHANGED', before: show(a), after: show(b) });
  }
}

/**
 * Item-level difference between the base version and the draft, grouped by the top-level area of the definition
 * (the same shape as `pfc.ProductVersion.diff`, which only compares two Locked versions). The version number itself
 * is ignored: a draft always differs from its base there.
 */
export function diffDefinitions(base: Json, draft: Json): { area: string; entries: DiffEntry[] }[] {
  const a = isObject(base) ? base : {};
  const b = isObject(draft) ? draft : {};
  const groups: { area: string; entries: DiffEntry[] }[] = [];
  for (const area of new Set([...Object.keys(a), ...Object.keys(b)])) {
    if (area === 'version') continue;
    const entries: DiffEntry[] = [];
    walk(area, `/${area}`, undefined, a[area], b[area], entries);
    if (entries.length > 0) groups.push({ area, entries });
  }
  return groups;
}
