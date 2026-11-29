import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Cmp } from '../../../api/generated/cmp';

/**
 * Annual returns (A1004) and ENFIA confirmations (BO-CMP-14 on BO-CMP-10). The server owns the lifecycle, the
 * maker-checker, the validation and the legal-status gate; the browser sends ids, decisions and text only.
 * TODO(hardening): no file download yet (the API returns file metadata only); the lines view is a first page only.
 */
type Schemas = Cmp['schemas'];
const root = '/api/cmp/v1/annual-returns';
const enfiaRoot = '/api/cmp/v1/enfia-confirmations';

export type AnnualReturnView = Schemas['AnnualReturnView'];
export type AnnualReturnFinding = Schemas['AnnualReturnFinding'];
export type AnnualReturnLine = Schemas['AnnualReturnLine'];
export type EnfiaConfirmationView = Schemas['EnfiaConfirmationView'];

export const returnStatuses = [
  'DRAFT',
  'READY',
  'SUBMITTED',
  'ACKNOWLEDGED',
  'REJECTED',
  'SUPERSEDED',
] as const;
export const enfiaStatuses = ['IMPORTED', 'PROPOSED', 'DECIDED', 'TRANSMITTED'] as const;

export interface ReturnFilter {
  status: string;
  returnType: string;
  referencePeriod: string;
}

interface Page<T> {
  items: T[];
  nextCursor?: string | null;
}

export function useReturns(filter: ReturnFilter) {
  return useQuery({
    queryKey: ['cmp', 'returns', 'query', filter],
    queryFn: ({ signal }) =>
      apiRequest<Page<AnnualReturnView>>(`${root}/query`, {
        query: {
          limit: 100,
          ...(filter.status ? { status: filter.status } : {}),
          ...(filter.returnType ? { returnType: filter.returnType } : {}),
          ...(filter.referencePeriod ? { referencePeriod: filter.referencePeriod } : {}),
        },
        signal,
      }),
  });
}

export function useReturn(id: string) {
  return useQuery({
    queryKey: ['cmp', 'returns', 'get', id],
    queryFn: async ({ signal }) =>
      (
        await apiRequest<{ annualReturn: AnnualReturnView }>(`${root}/${encodeURIComponent(id)}`, {
          signal,
        })
      ).annualReturn,
  });
}

export function useReturnLines(id: string, enabled: boolean) {
  return useQuery({
    queryKey: ['cmp', 'returns', 'lines', id],
    enabled,
    queryFn: ({ signal }) =>
      apiRequest<Page<AnnualReturnLine>>(`${root}/${encodeURIComponent(id)}/lines`, {
        query: { limit: 50 },
        signal,
      }),
  });
}

export type ReturnCommandName =
  'generate' | 'validate' | 'approve' | 'submit' | 'record-receipt' | 'amend';

export interface ReturnCommand {
  name: ReturnCommandName;
  body: Record<string, unknown>;
}

/** Any cmp.AnnualReturn command; one Idempotency-Key per user action. Success refreshes every returns read. */
export function useReturnCommand() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ command, key }: { command: ReturnCommand; key: string }) =>
      apiRequest<{ annualReturn: AnnualReturnView }>(`${root}/${command.name}`, {
        method: 'POST',
        body: command.body,
        idempotencyKey: key,
      }),
    onSuccess: async () => {
      await client.invalidateQueries({ queryKey: ['cmp', 'returns'] });
    },
  });
}

export interface EnfiaFilter {
  status: string;
  referenceYear: string;
  batchId: string;
}

export function useEnfia(filter: EnfiaFilter) {
  return useQuery({
    queryKey: ['cmp', 'enfia', 'query', filter],
    queryFn: ({ signal }) =>
      apiRequest<Page<EnfiaConfirmationView>>(`${enfiaRoot}/query`, {
        query: {
          limit: 100,
          ...(filter.status ? { status: filter.status } : {}),
          ...(filter.referenceYear ? { referenceYear: filter.referenceYear } : {}),
          ...(filter.batchId ? { batchId: filter.batchId } : {}),
        },
        signal,
      }),
  });
}

export type EnfiaCommandName = 'import' | 'propose' | 'decide' | 'transmit';

export interface EnfiaCommand {
  name: EnfiaCommandName;
  body: Record<string, unknown>;
}

export function useEnfiaCommand() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ command, key }: { command: EnfiaCommand; key: string }) =>
      apiRequest<Record<string, unknown>>(`${enfiaRoot}/${command.name}`, {
        method: 'POST',
        body: command.body,
        idempotencyKey: key,
      }),
    onSuccess: async () => {
      await client.invalidateQueries({ queryKey: ['cmp', 'enfia'] });
    },
  });
}

/** The api stores actors as ids ("dev:officer"); the session carries the canonical ActorKey ("USER:dev:officer"). */
export function sameActor(actorKey: string, other: string | null | undefined): boolean {
  if (!actorKey || !other) return false;
  const bare = (value: string): string => value.replace(/^USER:/, '');
  return bare(actorKey) === bare(other);
}
