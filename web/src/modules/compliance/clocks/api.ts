import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Cmp } from '../../../api/generated/cmp';

/**
 * Statutory clocks (BO-CMP-03): cmp.Clock.query / get, cmp.ClockDef.list and the clock commands. The server filters
 * by clock code and one status; the view (open, overdue, paused, closed) and the subject search are narrowed in the
 * browser over the first 200 instances.
 * TODO(hardening): server-side filters and cursor paging once the volume needs them, and a clock history read
 * (the contract has no history, so the drawer derives its timeline from the instance fields).
 */
type Schemas = Cmp['schemas'];

export type ClockInstance = Schemas['ClockQueryItem'];
export type ClockDef = Schemas['ClockDefListItem'];
export type ClockStatus = ClockInstance['status'];

interface Page<T> {
  items?: T[];
  nextCursor?: string | null;
}

const root = '/api/cmp/v1';

export function useClockList(code: string) {
  return useQuery({
    queryKey: ['cmp', 'clock', 'query', 'list', code],
    queryFn: ({ signal }) =>
      apiRequest<Page<ClockInstance>>(`${root}/clocks/query`, {
        query: { limit: 200, ...(code ? { code } : {}) },
        signal,
      }),
  });
}

/** cmp.Clock.get by instance id: the drawer's own read, so it shows what the server holds after a command. */
export function useClock(id: string) {
  return useQuery({
    queryKey: ['cmp', 'clock', 'get', id],
    queryFn: ({ signal }) =>
      apiRequest<Schemas['ClockGetResponse']>(`${root}/clocks/${encodeURIComponent(id)}`, {
        signal,
      }),
  });
}

/** cmp.ClockDef.list: the seeded and approved definitions, with the legal status of each value. */
export function useClockDefs() {
  return useQuery({
    queryKey: ['cmp', 'clock-def', 'list'],
    queryFn: ({ signal }) => apiRequest<Page<ClockDef>>(`${root}/clock-defs`, { signal }),
  });
}

export type ClockCommandName = 'pause' | 'resume' | 'extend' | 'stop' | 'cancel';

export const stopOutcomes = ['Met', 'Cured', 'Exercised', 'Withdrawn'] as const;

/** Extensions offered (ISO 8601 periods); the server refuses a clock whose definition is not extendable. */
export const extensionPeriods = ['P7D', 'P14D', 'P1M', 'P2M'] as const;

/** Any clock command. One Idempotency-Key per user action; every success refetches the clock reads. */
export function useClockCommand() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({
      name,
      body,
      key,
    }: {
      name: ClockCommandName;
      body: Record<string, unknown>;
      key: string;
    }) =>
      apiRequest<unknown>(`${root}/clocks/${name}`, { method: 'POST', body, idempotencyKey: key }),
    onSuccess: async () => {
      await client.invalidateQueries({ queryKey: ['cmp', 'clock'] });
    },
  });
}

export const isLive = (c: Pick<ClockInstance, 'status'>) =>
  c.status === 'RUNNING' || c.status === 'WARNED' || c.status === 'PAUSED';

/** Open and past its due instant, or already breached. */
export function isOverdueClock(c: ClockInstance, now: number = Date.now()): boolean {
  if (c.status === 'BREACHED') return true;
  return isLive(c) && !!c.deadline && Date.parse(c.deadline) < now;
}

export type ClockView = 'ALL' | 'OPEN' | 'OVERDUE' | 'PAUSED' | 'CLOSED';
export const clockViews: ClockView[] = ['ALL', 'OPEN', 'OVERDUE', 'PAUSED', 'CLOSED'];

export function inView(c: ClockInstance, view: ClockView, now: number): boolean {
  switch (view) {
    case 'OPEN':
      return isLive(c);
    case 'OVERDUE':
      return isOverdueClock(c, now);
    case 'PAUSED':
      return c.status === 'PAUSED';
    case 'CLOSED':
      return !isLive(c);
    default:
      return true;
  }
}

/** «POL/Policy/abc» for a subject reference. */
export const subjectText = (c: Pick<ClockInstance, 'subjectRef'>): string =>
  [c.subjectRef.module, c.subjectRef.type, c.subjectRef.id].join(' / ');

/** Legal status values that must not be relied on in Production (D-REG-04, OQ-008). */
export const isUnconfirmed = (legalStatus: string | undefined): boolean => {
  const s = (legalStatus ?? '').toUpperCase().replace(/[\s_-]/g, '');
  return s === 'UNVERIFIED' || s === 'PENDINGOPINION' || s === 'ILLUSTRATIVE' || s === '';
};

type Semantic = 'disabled' | 'pending-approval' | 'info' | 'success' | 'warning' | 'error';

export const clockSemantic: Record<string, Semantic> = {
  RUNNING: 'info',
  WARNED: 'warning',
  PAUSED: 'pending-approval',
  MET: 'success',
  BREACHED: 'error',
  ELAPSED: 'disabled',
  CANCELLED: 'disabled',
};

/** Whole days from now to the instant (negative once past), rounded toward the deadline. */
export function daysUntil(instant: string, now: number = Date.now()): number {
  const diff = Date.parse(instant) - now;
  return diff >= 0 ? Math.ceil(diff / 86_400_000) : -Math.ceil(-diff / 86_400_000);
}
