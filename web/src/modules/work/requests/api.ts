import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import { requestManagerRoles, requestRoles } from '../../../auth/roles';
import { useDevSession } from '../../../dev-auth/devAuth';

const base = '/api/wrk/v1/requests';

export const requestStatuses = [
  'OPEN',
  'INFO_REQUESTED',
  'ANSWERED',
  'WITHDRAWN',
  'CLOSED',
  'CONVERTED',
] as const;
export type RequestStatus = (typeof requestStatuses)[number];
export type SlaStatus = 'RUNNING' | 'MET' | 'BREACHED';
export type MessageKind = 'SUBMITTED' | 'REPLY' | 'INFO_REQUEST' | 'INFO_PROVIDED';

export interface RequestMessage {
  kind: MessageKind;
  body: string;
  author: string;
  at: string;
}

/** The request as WRK sends it (the `request` of the loosely typed responses; declared from RequestView). */
export interface WorkRequest {
  id: string;
  number: string;
  requestType: string;
  requesterRealm: string;
  requesterRef: string;
  channel: string;
  objectRef: string;
  subject: string;
  body: string;
  status: RequestStatus;
  activityId: string;
  activityNumber: string;
  queue: string;
  slaPolicy: string;
  targetAt: string;
  slaStatus: SlaStatus;
  answeredAt?: string | null;
  closedAt?: string | null;
  finalStatus?: 'CLOSED' | 'WITHDRAWN' | 'REJECTED' | null;
  closeReason?: string | null;
  complaintId?: string | null;
  complaintNumber?: string | null;
  createdBy: string;
  createdAt: string;
  updatedAt: string;
  recordVersion: number;
  messages?: RequestMessage[] | null;
}

interface ListPage {
  items: { request: WorkRequest }[];
  nextCursor?: string | null;
}

export function useCanUseRequests(): boolean {
  const roles = useDevSession()?.user.roles ?? [];
  return roles.some((r) => requestRoles.some((p) => p === r));
}

export function useIsRequestManager(): boolean {
  const roles = useDevSession()?.user.roles ?? [];
  return roles.some((r) => requestManagerRoles.some((p) => p === r));
}

export const requestKeys = { all: ['wrk', 'requests'] as const };

/** wrk.Request.list with the optional status filter, «load more» by cursor. */
export function useRequestList(status: RequestStatus | null) {
  return useInfiniteQuery({
    queryKey: [...requestKeys.all, 'list', status ?? 'ALL'],
    initialPageParam: null as string | null,
    queryFn: ({ signal, pageParam }) =>
      apiRequest<ListPage>(base, {
        query: { ...(status ? { status } : {}), ...(pageParam ? { cursor: pageParam } : {}) },
        signal,
      }),
    getNextPageParam: (last) => last.nextCursor ?? undefined,
    select: (data) => ({ requests: data.pages.flatMap((p) => p.items.map((i) => i.request)) }),
  });
}

/** wrk.Request.get: one request with its message thread. */
export function useRequest(id: string | null) {
  return useQuery({
    queryKey: [...requestKeys.all, 'one', id],
    enabled: id !== null,
    queryFn: ({ signal }) =>
      apiRequest<{ request: WorkRequest }>(`${base}/${encodeURIComponent(id ?? '')}`, { signal }),
    select: (r) => r.request,
  });
}

// eslint-disable-next-line @typescript-eslint/no-unnecessary-type-parameters -- TVars types the wrapper's mutation
function useRequestCommand<TVars>(path: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ body, key }: { body: TVars; key: string }) =>
      apiRequest<{ request: WorkRequest }>(`${base}/${path}`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: requestKeys.all });
    },
  });
}

export interface SubmitBody {
  requestType: string;
  objectRef: string;
  subject: string;
  body: string;
}

export function useSubmitRequest() {
  return useRequestCommand<SubmitBody>('submit');
}

export interface TextBody {
  id: string;
  text: string;
  outcome?: 'CLOSED' | 'REJECTED';
}

export function useReplyRequest() {
  return useRequestCommand<TextBody>('reply');
}

export function useRequestInfo() {
  return useRequestCommand<TextBody>('request-info');
}

export function useWithdrawRequest() {
  return useRequestCommand<TextBody>('withdraw');
}

export function useCloseRequest() {
  return useRequestCommand<TextBody>('close');
}

export function useToComplaint() {
  return useRequestCommand<{ id: string; description?: string; vulnerable?: boolean }>(
    'to-complaint',
  );
}
