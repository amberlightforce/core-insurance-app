import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useMemo } from 'react';

import { apiRequest } from '../../../api/client';

/**
 * Cession review, preview, rerun and exception workflow (BO-RI-24, over BO-RI-07). The contract leaves the payload
 * fields Unspecified, so the shapes below mirror what `Cession/CessionOperations.cs` and `RiReadModels.cs` return.
 * Amounts are decimal strings (EUR; the cession rows carry no currency yet). The browser sends ids, an assignee
 * name and a reason only; roles and amounts are the server's (PITFALLS 1-7).
 */
const root = '/api/ri/v1';
const pageSize = 100;

export interface CessionItem {
  intervals: { cessionId: string; termId: string; contractYear: number; setKey?: string | null };
  shares: { treatyId: string; mode: string; writtenPremium: string; target: string };
  deltas: { bookedBefore: string; delta: string; recordedAt: string };
}

export interface ExceptionView {
  exceptionId: string;
  termId: string;
  sourceEventId?: string | null;
  code: string;
  detail?: string | null;
  recordedAt: string;
  status: ExceptionStatus;
  assignee?: string | null;
  assignedAt?: string | null;
  resolvedAt?: string | null;
  resolvedBy?: string | null;
  resolution?: string | null;
  resolutionReason?: string | null;
  rerunCount: number;
  lastRerunAt?: string | null;
  rerunOutcome?: { code: string; detail?: string | null } | null;
}

export type ExceptionStatus = 'OPEN' | 'ASSIGNED' | 'RESOLVED';

export interface DeltaView {
  cessionId: string;
  termId: string;
  treatyId: string;
  contractYear: number;
  runId?: string | null;
  writtenPremium: string;
  target: string;
  bookedBefore: string;
  delta: string;
  recordedAt: string;
}

export interface ExceptionItem {
  exception: ExceptionView;
  deltas: DeltaView[];
}

/** One treaty's share of a term: a preview line, or one replayed term of a rerun (no share % on a rerun). */
export interface PlanLine {
  termId: string | null;
  treatyId: string;
  contractYear: number;
  sharePct?: string;
  writtenPremium: string;
  target: string;
  booked: string;
  delta: string;
  cessionId?: string | null;
}

export interface PreviewResult {
  shares: PlanLine[];
  capacity: { cededTarget: string; booked: string; toBook: string; treaties: number };
  gaps: { termId: string | null; coverageCode: string; code: string; detail?: string | null }[];
}

export interface RerunResult {
  preview: PlanLine[];
  runId: string;
}

export interface ExceptionResult {
  exception: ExceptionView;
  deltas: DeltaView[];
}

interface Page<T> {
  items: T[];
  nextCursor: string | null;
}

export const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** ri.Cession.listByPolicy: the cession rows of one policy's terms. Disabled until a valid policy id is given. */
export function useCessionsByPolicy(policyId: string | null) {
  const query = useInfiniteQuery({
    queryKey: ['ri', 'cessions', 'by-policy', policyId],
    enabled: policyId !== null,
    initialPageParam: null as string | null,
    queryFn: ({ pageParam, signal }) =>
      apiRequest<Page<CessionItem>>(`${root}/cessions/list-by-policy`, {
        query: { policy: policyId, limit: pageSize, cursor: pageParam },
        signal,
      }),
    getNextPageParam: (last) => last.nextCursor,
  });
  const pages = query.data?.pages;
  const items = useMemo<CessionItem[]>(() => pages?.flatMap((p) => p.items) ?? [], [pages]);
  return { query, items };
}

/** ri.Cession.get. */
export function useCession(cessionId: string) {
  return useQuery({
    queryKey: ['ri', 'cessions', 'get', cessionId],
    queryFn: ({ signal }) =>
      apiRequest<CessionItem>(`${root}/cessions/${encodeURIComponent(cessionId)}`, {
        signal,
      }),
  });
}

/** ri.CessionException.list. */
export function useCessionExceptions() {
  const query = useInfiniteQuery({
    queryKey: ['ri', 'cession-exceptions', 'list'],
    initialPageParam: null as string | null,
    queryFn: ({ pageParam, signal }) =>
      apiRequest<Page<ExceptionItem>>(`${root}/cession-exceptions`, {
        query: { limit: pageSize, cursor: pageParam },
        signal,
      }),
    getNextPageParam: (last) => last.nextCursor,
  });
  const pages = query.data?.pages;
  const items = useMemo<ExceptionItem[]>(() => pages?.flatMap((p) => p.items) ?? [], [pages]);
  return { query, items };
}

/** ri.Cession.preview: a dry run of the intake for a policy or term; nothing is written. */
export function usePreviewCessions() {
  return useMutation({
    mutationFn: ({ policyId }: { policyId: string }) =>
      apiRequest<PreviewResult>(`${root}/cessions/preview`, {
        method: 'POST',
        body: { riskDescription: { policyId } },
      }),
  });
}

export interface RerunRequest {
  scope: { policyId: string } | { termId: string };
  reason: string;
}

/** ri.Cession.rerun: replays the policy or term and writes only the deltas. A dry run writes nothing. */
export function rerunCession(request: RerunRequest, dryRun: boolean, idempotencyKey: string) {
  return apiRequest<RerunResult>(`${root}/cessions/rerun`, {
    method: 'POST',
    body: request,
    idempotencyKey,
    ...(dryRun ? { query: { dryRun: true } } : {}),
  });
}

export function assignException(
  exceptionId: string,
  assignee: string,
  reason: string,
  idempotencyKey: string,
) {
  return apiRequest<ExceptionResult>(`${root}/cession-exceptions/assign`, {
    method: 'POST',
    body: {
      filters: { exceptionId },
      action: { assignee },
      ...(reason ? { reason } : {}),
    },
    idempotencyKey,
  });
}

export function resolveException(
  exceptionId: string,
  reason: string,
  dryRun: boolean,
  idempotencyKey: string,
) {
  return apiRequest<ExceptionResult>(`${root}/cession-exceptions/resolve`, {
    method: 'POST',
    body: { filters: { exceptionId }, action: { kind: 'RESOLVE' }, reason },
    idempotencyKey,
    ...(dryRun ? { query: { dryRun: true } } : {}),
  });
}

export function rerunException(
  exceptionId: string,
  reason: string,
  dryRun: boolean,
  idempotencyKey: string,
) {
  return apiRequest<ExceptionResult>(`${root}/cession-exceptions/rerun`, {
    method: 'POST',
    body: { filters: { exceptionId }, action: { kind: 'RERUN' }, ...(reason ? { reason } : {}) },
    idempotencyKey,
    ...(dryRun ? { query: { dryRun: true } } : {}),
  });
}

/** After a real (not dry) command the cession reads and the exception list are read again. */
export function useRefreshCessions() {
  const client = useQueryClient();
  return () => client.invalidateQueries({ queryKey: ['ri'] });
}
