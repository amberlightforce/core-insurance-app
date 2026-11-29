import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type {
  ApprovalListPage,
  ProductVersionCancelScheduleRequest,
  ProductVersionCancelScheduleResponse,
  ProductVersionDecideFallbackRequest,
  ProductVersionDecideFallbackResponse,
  ProductVersionDiffResponse,
  ProductVersionEmergencyFallbackRequest,
  ProductVersionEmergencyFallbackResponse,
  ProductVersionScheduleRequest,
  ProductVersionScheduleResponse,
  ProductVersionSignOffRequest,
  ProductVersionSignOffResponse,
  ProductVersionSubmitRequest,
  ProductVersionSubmitResponse,
} from '../../../api/types';

const pfc = '/api/pfc/v1/product-versions';

export const releaseApprovalType = 'PFC.Release';
export const fallbackApprovalType = 'PFC.Fallback';

type Approval = NonNullable<ApprovalListPage['items']>[number];

/** plt.Approval.list: the pending approvals of one PFC type (the PLT inbox, filtered here; the API has no type filter). */
export function usePfcApprovals(type: string) {
  return useQuery({
    queryKey: ['pfc', 'approvals', type],
    queryFn: async ({ signal }): Promise<Approval[]> => {
      const page = await apiRequest<ApprovalListPage>('/api/plt/v1/approval', {
        query: { status: 'PendingApproval', limit: 200 },
        signal,
      });
      return (page.items as Approval[]).filter((a) => a.request.type === type);
    },
  });
}

/** pfc.ProductVersion.diff between two Locked versions of a product (BO-PFC-03). */
export function useVersionDiff(product: string, from: string | null, to: string | null) {
  return useQuery({
    queryKey: ['pfc', 'diff', product, from, to],
    enabled: from !== null && to !== null && from !== to,
    queryFn: ({ signal }) =>
      apiRequest<ProductVersionDiffResponse>(`${pfc}/diff`, {
        query: { product, from, to },
        signal,
      }),
  });
}

function useRefresh() {
  const client = useQueryClient();
  return () => Promise.all([client.invalidateQueries({ queryKey: ['pfc'] })]);
}

interface Command<Req> {
  request: Req;
  key: string;
  dryRun?: boolean;
}

function command<Req, Res>(path: string) {
  return ({ request, key, dryRun }: Command<Req>) =>
    apiRequest<Res>(`${pfc}/${path}`, {
      method: 'POST',
      body: request,
      idempotencyKey: key,
      ...(dryRun ? { query: { dryRun: true } } : {}),
    });
}

/** pfc.ProductVersion.submit; with `dryRun` only the lint checks run (nothing is submitted). */
export function useSubmitRelease() {
  const refresh = useRefresh();
  return useMutation({
    mutationFn: command<ProductVersionSubmitRequest, ProductVersionSubmitResponse>('submit'),
    onSuccess: refresh,
  });
}

/** pfc.ProductVersion.signOff: the checker approves or returns (maker ≠ checker is enforced by the API). */
export function useSignOffRelease() {
  const refresh = useRefresh();
  return useMutation({
    mutationFn: command<ProductVersionSignOffRequest, ProductVersionSignOffResponse>('sign-off'),
    onSuccess: refresh,
  });
}

/** pfc.ProductVersion.schedule; with `dryRun` the windows are validated, nothing is scheduled. */
export function useScheduleRelease() {
  const refresh = useRefresh();
  return useMutation({
    mutationFn: command<ProductVersionScheduleRequest, ProductVersionScheduleResponse>('schedule'),
    onSuccess: refresh,
  });
}

export function useCancelSchedule() {
  const refresh = useRefresh();
  return useMutation({
    mutationFn: command<ProductVersionCancelScheduleRequest, ProductVersionCancelScheduleResponse>(
      'cancel-schedule',
    ),
    onSuccess: refresh,
  });
}

/** pfc.ProductVersion.fallback; with `dryRun` it returns the preview and creates nothing. */
export function useRequestFallback() {
  const refresh = useRefresh();
  return useMutation({
    mutationFn: command<
      ProductVersionEmergencyFallbackRequest,
      ProductVersionEmergencyFallbackResponse
    >('fallback'),
    onSuccess: refresh,
  });
}

export function useDecideFallback() {
  const refresh = useRefresh();
  return useMutation({
    mutationFn: command<ProductVersionDecideFallbackRequest, ProductVersionDecideFallbackResponse>(
      'decide-fallback',
    ),
    onSuccess: refresh,
  });
}
