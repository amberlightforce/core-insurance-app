import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Plt } from '../../../api/generated/plt';
import { useDevSession } from '../../../dev-auth/devAuth';

type Schemas = Plt['schemas'];
export type ApprovalView = Schemas['ApprovalView'];
export type ApprovalStatus = Schemas['ApprovalStatus'];
export type ApprovalDecisionView = Schemas['ApprovalDecisionView'];
export type ApprovalListItem = Schemas['ApprovalListItem'];
export type ApprovalGetResponse = Schemas['ApprovalGetResponse'];
export type ApprovalDecideRequest = Schemas['ApprovalDecideRequest'];
export type ApprovalWithdrawRequest = Schemas['ApprovalWithdrawRequest'];

const base = '/api/plt/v1/approval';

/** Statuses the history tab can show (the inbox itself is always PendingApproval). */
export const historyStatuses = ['Approved', 'Rejected', 'Withdrawn'] as const;

/**
 * plt.Approval.list: the caller's role inbox. The operation has no object filter and never returns the caller's own
 * requests (maker, on-behalf-of and editors are excluded server-side), so «requested by me» cannot be listed.
 * TODO(hardening): a plt.Approval.list `makerId` / `mine` filter would let the page list own requests.
 */
export function useApprovals(status: ApprovalStatus) {
  return useInfiniteQuery({
    queryKey: ['plt', 'approvals', status],
    initialPageParam: null as string | null,
    queryFn: ({ signal, pageParam }) =>
      apiRequest<Schemas['ApprovalListPage']>(base, {
        signal,
        query: { status, ...(pageParam ? { cursor: pageParam } : {}) },
      }),
    getNextPageParam: (last) => last.nextCursor ?? undefined,
    select: (data) => ({ items: data.pages.flatMap((p) => p.items) }),
  });
}

/** plt.Approval.get. */
export function useApproval(id: string) {
  return useQuery({
    queryKey: ['plt', 'approval', id],
    enabled: id !== '',
    queryFn: ({ signal }) =>
      apiRequest<ApprovalGetResponse>(`${base}/${encodeURIComponent(id)}`, { signal }),
  });
}

/** plt.Approval.decide: approve or reject the exact content hash the checker reviewed. */
export function useDecide() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (input: { request: ApprovalDecideRequest; key: string }) =>
      apiRequest<Schemas['ApprovalDecideResponse']>(`${base}/decide`, {
        method: 'POST',
        body: input.request,
        idempotencyKey: input.key,
      }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['plt'] }),
  });
}

/** plt.Approval.withdraw: the maker withdraws their own pending request. */
export function useWithdraw() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (input: { request: ApprovalWithdrawRequest; key: string }) =>
      apiRequest<Schemas['ApprovalWithdrawResponse']>(`${base}/withdraw`, {
        method: 'POST',
        body: input.request,
        idempotencyKey: input.key,
      }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['plt'] }),
  });
}

/** Whether the signed-in user is the maker of the request: they never see approve (four eyes). */
export function useIsMaker(request: ApprovalView): boolean {
  const user = useDevSession()?.user;
  if (!user) return false;
  const id = request.maker.id;
  return id === user.actorKey || id === user.id || id.endsWith(`:${user.id}`);
}

/** «3 d 4 h», «5 h 10 min», «<1 min»: the time a request has waited. */
export function ageParts(
  from: string,
  now: number = Date.now(),
): { d: number; h: number; m: number } {
  const minutes = Math.max(0, Math.floor((now - new Date(from).getTime()) / 60000));
  return { d: Math.floor(minutes / 1440), h: Math.floor((minutes % 1440) / 60), m: minutes % 60 };
}
