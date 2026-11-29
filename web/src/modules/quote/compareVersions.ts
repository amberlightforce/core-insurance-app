import type { QuoteVersionView } from '../../api/types';

/**
 * Field-level comparison of two quote versions, computed in the browser from `pol.Job.get`.
 * TODO(hardening): switch to `pol.Job.compareVersions` once BO-POL-04 implements it on the server.
 */
export interface CompareRow {
  /** Dotted path, e.g. `vehicles[ABC123].use` or `charges[MTPL/PREMIUM].amount`. */
  path: string;
  group: 'summary' | 'charges' | 'risk' | 'issues';
  left: string | null;
  right: string | null;
  changed: boolean;
}

type Json = unknown;

const isRecord = (v: Json): v is Record<string, Json> =>
  typeof v === 'object' && v !== null && !Array.isArray(v);

/** Element key of an array item: a static locator, else a plate/code/id, else the position. */
function elementKey(item: Json, index: number): string {
  if (isRecord(item)) {
    for (const k of [
      'locator',
      'plate',
      'driverRef',
      'coverageCode',
      'code',
      'id',
      'questionSetCode',
    ]) {
      const v = item[k];
      if (typeof v === 'string' && v !== '') return /^[0-9a-f]{8}-/i.test(v) ? v.slice(0, 8) : v;
    }
  }
  return String(index);
}

/** Flattens a JSON value into `path → text` leaves; array items are keyed by their element key. */
export function flatten(value: Json, prefix = '', out = new Map<string, string>()) {
  if (Array.isArray(value)) {
    value.forEach((item, i) => {
      flatten(item, `${prefix}[${elementKey(item, i)}]`, out);
    });
    if (value.length === 0 && prefix) out.set(prefix, '[]');
  } else if (isRecord(value)) {
    for (const [k, v] of Object.entries(value)) flatten(v, prefix ? `${prefix}.${k}` : k, out);
  } else if (value !== null && value !== undefined) {
    out.set(prefix, typeof value === 'string' ? value : JSON.stringify(value));
  }
  return out;
}

function diff(
  group: CompareRow['group'],
  a: Map<string, string>,
  b: Map<string, string>,
  hidden: (path: string) => boolean = () => false,
): CompareRow[] {
  const paths = [...new Set([...a.keys(), ...b.keys()])].filter((p) => !hidden(p)).sort();
  return paths.map((path) => {
    const left = a.get(path) ?? null;
    const right = b.get(path) ?? null;
    return { path, group, left, right, changed: left !== right };
  });
}

const money = (m: { amount: string; currency: string } | undefined) =>
  m ? `${m.amount} ${m.currency}` : null;

/** Output-only members that differ between versions without meaning a change of the quote. */
const noise = (path: string) => /(^|\.)(plateNormalised|chargeId|transactionId)$/.test(path);

export function compareVersions(left: QuoteVersionView, right: QuoteVersionView): CompareRow[] {
  const summary = (v: QuoteVersionView) =>
    new Map(
      Object.entries({
        premium: money(v.premium),
        taxes: money(v.taxes),
        total: money(v.total),
        validUntil: v.validUntil ?? null,
      }).filter((e): e is [string, string] => e[1] !== null),
    );
  const charges = (v: QuoteVersionView) =>
    flatten(
      v.charges.map((c) => ({
        locator: `${c.coverageCode}/${c.chargeType}/${c.elementLocator.slice(0, 8)}`,
        annualRate: c.annualRate,
        amount: money(c.amount),
      })),
      'charges',
    );
  const issues = (v: QuoteVersionView) =>
    flatten(
      v.issues.map((i) => ({
        locator: i.issueKey,
        severity: i.severity,
        status: i.approvalStatus,
      })),
      'issues',
    );
  return [
    ...diff('summary', summary(left), summary(right)),
    ...diff('charges', charges(left), charges(right)),
    ...diff('risk', flatten(left.riskTree), flatten(right.riskTree), noise),
    ...diff('issues', issues(left), issues(right)),
  ];
}
