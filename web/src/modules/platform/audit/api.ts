import { useInfiniteQuery, useMutation } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Plt } from '../../../api/generated/plt';

type Schemas = Plt['schemas'];
export type AuditItem = Schemas['AuditQueryItem'];
export type AuditVerifyResponse = Schemas['AuditVerifyResponse'];
export type AuditExportResponse = Schemas['AuditExportResponse'];

const base = '/api/plt/v1/audit';

/** Server limits (BO-PLT-01): query ≤ 366 days, export ≤ 92 days, chain verification ≤ 31 days. */
export const maxQueryDays = 366;
export const maxExportDays = 92;
export const maxVerifyDays = 31;

/** The filters of plt.Audit.query; empty strings mean «not filtered». `from` / `to` are yyyy-MM-dd (UTC days, inclusive). */
export interface AuditFilters {
  entityType: string;
  entityId: string;
  actor: string;
  action: string;
  correlationId: string;
  from: string;
  to: string;
}

export const emptyFilters: AuditFilters = {
  entityType: '',
  entityId: '',
  actor: '',
  action: '',
  correlationId: '',
  from: '',
  to: '',
};

const dayMs = 86_400_000;

/** Whole UTC days from `from` to `to` inclusive; 0 when either is empty or the range is reversed. */
export function daysInRange(from: string, to: string): number {
  if (!from || !to) return 0;
  const n = Math.round((Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / dayMs);
  return n < 0 ? 0 : n + 1;
}

/** `to` is inclusive in the form, the API's `to` is exclusive: the next UTC midnight. */
function exclusiveEnd(day: string): string {
  return new Date(Date.parse(`${day}T00:00:00Z`) + dayMs).toISOString();
}

/** The filters as the API's own parameter shape: blank values dropped, days turned into UTC instants. */
export function filterParams(f: AuditFilters): Record<string, string> {
  const out: Record<string, string> = {};
  for (const key of ['entityType', 'entityId', 'actor', 'action', 'correlationId'] as const) {
    const v = f[key].trim();
    if (v) out[key] = v;
  }
  if (f.from) out.from = `${f.from}T00:00:00.000Z`;
  if (f.to) out.to = exclusiveEnd(f.to);
  return out;
}

/** The first problem with the filters the server would refuse, as an i18n key under `audit.filters`; null when fine. */
export function filterProblem(f: AuditFilters): 'reversed' | 'tooWide' | null {
  if (f.from && f.to && f.to < f.from) return 'reversed';
  if (daysInRange(f.from, f.to) > maxQueryDays) return 'tooWide';
  return null;
}

/** plt.Audit.query: keyset paged, newest first. */
export function useAuditQuery(filters: AuditFilters) {
  return useInfiniteQuery({
    queryKey: ['plt', 'audit', filters],
    initialPageParam: null as string | null,
    queryFn: ({ signal, pageParam }) =>
      apiRequest<Schemas['AuditQueryPage']>(`${base}/query`, {
        signal,
        query: { ...filterParams(filters), ...(pageParam ? { cursor: pageParam } : {}) },
      }),
    getNextPageParam: (last) => last.nextCursor ?? undefined,
    select: (data) => ({ items: data.pages.flatMap((p) => p.items) }),
  });
}

/** plt.Audit.verify: re-computes the hash chain of each day in the range. */
export function useVerifyChain() {
  return useMutation({
    mutationFn: (input: { from: string; to: string; key: string }) =>
      apiRequest<AuditVerifyResponse>(`${base}/verify`, {
        method: 'POST',
        body: { from: input.from, to: input.to },
        idempotencyKey: input.key,
      }),
  });
}

/** plt.Audit.export: the CSV of the current filters, inline (capped at 5000 rows). */
export function useExportAudit() {
  return useMutation({
    mutationFn: (input: { filters: AuditFilters; key: string }) =>
      apiRequest<AuditExportResponse>(`${base}/export`, {
        method: 'POST',
        body: filterParams(input.filters),
        idempotencyKey: input.key,
      }),
  });
}

/** One field-level change of an audit record, as stored: values of personal-data classes P2/P3 arrive redacted. */
export interface AuditChange {
  field: string;
  before: unknown;
  after: unknown;
  pdClass: string | undefined;
  /** True when the value must not be shown: redacted by the server, or classified P2/P3 (never shown unmasked). */
  masked: boolean;
}

const isRedacted = (v: unknown): boolean =>
  typeof v === 'object' && v !== null && (v as { redacted?: unknown }).redacted === true;

/** Reads the `changes` JSON array defensively; anything classified P2 or higher is masked even if sent in clear. */
export function parseChanges(changes: unknown): AuditChange[] {
  if (!Array.isArray(changes)) return [];
  return changes.flatMap((raw: unknown) => {
    if (typeof raw !== 'object' || raw === null) return [];
    const c = raw as Record<string, unknown>;
    const pdClass = typeof c.pdClass === 'string' ? c.pdClass : undefined;
    const sensitive = pdClass === 'P2' || pdClass === 'P3' || pdClass === 'P4';
    return [
      {
        field: typeof c.field === 'string' ? c.field : '',
        before: c.before,
        after: c.after,
        pdClass,
        masked: sensitive || isRedacted(c.before) || isRedacted(c.after),
      },
    ];
  });
}

/** A change value as text: «—» for none, JSON for objects. Never call it for a masked change. */
export function valueText(value: unknown): string {
  if (value === null || value === undefined) return '—';
  return typeof value === 'string' ? value : JSON.stringify(value);
}

/** Saves text as a file through a Blob URL; false when the browser refuses. */
export function saveTextFile(fileName: string, contentType: string, text: string): boolean {
  try {
    const url = URL.createObjectURL(new Blob([text], { type: contentType }));
    try {
      const link = document.createElement('a');
      link.href = url;
      link.download = fileName;
      document.body.append(link);
      link.click();
      link.remove();
    } finally {
      URL.revokeObjectURL(url);
    }
    return true;
  } catch {
    return false;
  }
}
