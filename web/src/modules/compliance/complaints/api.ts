import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Cmp } from '../../../api/generated/cmp';

/**
 * Complaints list (BO-CMP-01) on cmp.Complaint.query. The server filters by status only; class (category),
 * channel and overdue are narrowed in the browser over the page it returns.
 * TODO(hardening): server-side filters and cursor paging once the query takes them (today: first 200).
 */
type Schemas = Cmp['schemas'];

export type ComplaintItem = Schemas['ComplaintQueryItem'];
export type ComplaintView = Schemas['ComplaintView'];
export type ComplaintDeadline = Schemas['ComplaintDeadlineView'];

export const complaintStatuses = [
  'RECEIVED',
  'ACKNOWLEDGED',
  'UNDER_INVESTIGATION',
  'ANSWERED',
  'ESCALATED',
  'CLOSED',
] as const;

interface Page<T> {
  items: T[];
  nextCursor?: string | null;
}

export function useComplaintList(status: string) {
  return useQuery({
    queryKey: ['cmp', 'complaint', 'query', 'list', status],
    queryFn: ({ signal }) =>
      apiRequest<Page<ComplaintItem>>('/api/cmp/v1/complaints/query', {
        query: { limit: 200, ...(status ? { status } : {}) },
        signal,
      }),
  });
}

/** Clock statuses that are still ticking. */
const openClock = (d: ComplaintDeadline) =>
  d.status === 'RUNNING' || d.status === 'WARNED' || d.status === 'PAUSED';

/** The deadline the officer has to watch: the earliest ticking clock, or null when none. */
export function nextDeadline(item: ComplaintItem): ComplaintDeadline | null {
  const open = (item.deadlines ?? []).filter((d) => openClock(d) && d.deadline);
  open.sort((a, b) => (a.deadline ?? '').localeCompare(b.deadline ?? ''));
  return open[0] ?? null;
}

/** Whole days from now to the instant (negative once past), rounded toward the deadline. */
export function daysUntil(instant: string, now: number = Date.now()): number {
  const diff = Date.parse(instant) - now;
  return diff >= 0 ? Math.ceil(diff / 86_400_000) : -Math.ceil(-diff / 86_400_000);
}

/** A complaint is overdue when it is open and a clock is breached or its deadline has passed. */
export function isOverdue(item: ComplaintItem, now: number = Date.now()): boolean {
  if (item.complaint?.status === 'CLOSED') return false;
  if ((item.deadlines ?? []).some((d) => d.status === 'BREACHED')) return true;
  const next = nextDeadline(item);
  return next?.deadline ? Date.parse(next.deadline) < now : false;
}

/** A complaint as every read and command returns it (cmp.yaml ComplaintGetResponse and the command results). */
export type ComplaintCase = Schemas['ComplaintGetResponse'];
export type ComplaintActionEntry = Schemas['ComplaintActionView'];

export const complaintOutcomes = ['UPHELD', 'PARTIALLY_UPHELD', 'REJECTED'] as const;
export type ComplaintOutcome = (typeof complaintOutcomes)[number];

/** Investigation step kinds offered in the dialog (the contract leaves the kind an open string). */
export const actionKinds = ['CONTACT', 'REQUEST_INFO', 'REVIEW', 'OTHER'] as const;

const root = '/api/cmp/v1/complaints';

/** cmp.Complaint.get. */
export function useComplaint(id: string) {
  return useQuery({
    queryKey: ['cmp', 'complaint', 'get', id],
    queryFn: ({ signal }) =>
      apiRequest<ComplaintCase>(`${root}/${encodeURIComponent(id)}`, { signal }),
  });
}

/** cmp.Complaint.procedureText: the published complaint-handling procedure the reply is drafted against. */
export function useProcedureText(language: string, enabled: boolean) {
  return useQuery({
    queryKey: ['cmp', 'complaint', 'procedure-text', language],
    enabled,
    queryFn: ({ signal }) =>
      apiRequest<Schemas['ComplaintProcedureTextResponse']>(`${root}/procedure-text`, {
        query: { language },
        signal,
      }),
  });
}

export type ComplaintCommandName =
  | 'classify'
  | 'link'
  | 'acknowledge'
  | 'add-action'
  | 'submit-reply'
  | 'approve-reply'
  | 'escalate'
  | 'close';

/**
 * Any cmp.Complaint command on a case. One Idempotency-Key per user action (reused on retry by the caller). The
 * server decides state, four eyes (the approver differs from the reply's author) and the redress rules; every
 * success refetches the case and the lists.
 */
export function useComplaintCommand() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({
      name,
      body,
      key,
    }: {
      name: ComplaintCommandName;
      body: Record<string, unknown>;
      key: string;
    }) =>
      apiRequest<ComplaintCase>(`${root}/${name}`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: async () => {
      await client.invalidateQueries({ queryKey: ['cmp', 'complaint'] });
    },
  });
}

const code = (value: string | undefined) => (value ?? '').toUpperCase();

/** The reply clock, the acknowledgement clock (undefined while the 5 business days are not configured, BO-CMP-05). */
export function clockOf(
  deadlines: ComplaintDeadline[] | undefined,
  clockCode: string,
): ComplaintDeadline | undefined {
  return (deadlines ?? []).find((d) => code(d.clockCode) === clockCode);
}

/** Outcome as the server stores it («upheld») to the contract's upper-case enum. */
export const normaliseOutcome = (value: string | undefined): string => code(value);

/** The api stores actors as «dev:dpo», the session carries «USER:dev:dpo»: compare without the prefix. */
export function sameActor(a: string | undefined, b: string | undefined): boolean {
  const bare = (v: string | undefined) => (v ?? '').replace(/^USER:/, '');
  return bare(a) !== '' && bare(a) === bare(b);
}
