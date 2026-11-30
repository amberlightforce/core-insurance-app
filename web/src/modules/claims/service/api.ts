import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Clm } from '../../../api/generated/clm';

/**
 * Vendor services and invoices, claim diary, conversations and the fraud / SIU panel (BO-CLM-09/10/11/12).
 * The browser sends ids, versions and the user's own words; statuses, bands and referral reasons come from CLM.
 */
type S = Clm['schemas'];
export type ServiceView = S['ServiceView'];
export type ServiceRequestRequest = S['ServiceRequestRequest'];
export type ServiceUpdateRequest = S['ServiceUpdateRequest'];
export type ServiceCancelRequest = S['ServiceCancelRequest'];
export type VendorInvoiceView = S['VendorInvoiceView'];
export type VendorInvoiceSubmitRequest = S['VendorInvoiceSubmitRequest'];
export type VendorInvoiceDecideRequest = S['VendorInvoiceDecideRequest'];
export type DiaryEntryView = S['DiaryEntryView'];
export type DiaryCreateRequest = S['DiaryCreateRequest'];
export type ConversationMessageView = S['ConversationMessageView'];
export type ConversationSendRequest = S['ConversationSendRequest'];
export type ConversationScheduleRequest = S['ConversationScheduleRequest'];
export type FraudScoreResponse = S['FraudScoreResponse'];
export type SiuConcludeRequest = S['SiuConcludeRequest'];
export type SiuConcludeResponse = S['SiuConcludeResponse'];

const clm = '/api/clm/v1';

const post = <TResponse>(path: string, body: unknown, idempotencyKey: string) =>
  apiRequest<TResponse>(`${clm}/${path}`, { method: 'POST', body, idempotencyKey });

export function useServices(claimId: string) {
  return useQuery({
    queryKey: ['clm', 'services', claimId],
    queryFn: ({ signal }) =>
      apiRequest<{ items?: ServiceView[] }>(
        `${clm}/claims/${encodeURIComponent(claimId)}/services`,
        { signal },
      ),
  });
}

export function useDiary(claimId: string) {
  return useQuery({
    queryKey: ['clm', 'diary', claimId],
    queryFn: ({ signal }) =>
      apiRequest<{ items?: DiaryEntryView[] }>(
        `${clm}/claims/${encodeURIComponent(claimId)}/diary`,
        { signal },
      ),
  });
}

export function useConversation(claimId: string) {
  return useQuery({
    queryKey: ['clm', 'conversation', claimId],
    queryFn: ({ signal }) =>
      apiRequest<{ items?: ConversationMessageView[] }>(`${clm}/conversations`, {
        query: { claimId, limit: 50 },
        signal,
      }),
  });
}

/** A command that reloads one claim-file list after success. */
function useListCommand<TRequest, TResponse>(
  claimId: string,
  list: string,
  run: (request: TRequest, key: string) => Promise<TResponse>,
) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ request, key }: { request: TRequest; key: string }) => run(request, key),
    onSuccess: () => client.invalidateQueries({ queryKey: ['clm', list, claimId] }),
  });
}

export const useRequestService = (claimId: string) =>
  useListCommand<ServiceRequestRequest, { service: ServiceView }>(claimId, 'services', (r, k) =>
    post('services/request', r, k),
  );

export const useUpdateService = (claimId: string) =>
  useListCommand<{ serviceId: string; body: ServiceUpdateRequest }, { service: ServiceView }>(
    claimId,
    'services',
    (r, k) =>
      apiRequest(`${clm}/services/${encodeURIComponent(r.serviceId)}`, {
        method: 'PATCH',
        body: r.body,
        idempotencyKey: k,
      }),
  );

export const useCancelService = (claimId: string) =>
  useListCommand<ServiceCancelRequest, { service: ServiceView }>(claimId, 'services', (r, k) =>
    post('services/cancel', r, k),
  );

export const useSubmitInvoice = (claimId: string) =>
  useListCommand<VendorInvoiceSubmitRequest, { invoice: VendorInvoiceView }>(
    claimId,
    'services',
    (r, k) => post('vendor-invoices/submit', r, k),
  );

export const useDecideInvoice = (claimId: string) =>
  useListCommand<VendorInvoiceDecideRequest, { invoice: VendorInvoiceView }>(
    claimId,
    'services',
    (r, k) => post('vendor-invoices/decide', r, k),
  );

export const useCreateDiary = (claimId: string) =>
  useListCommand<DiaryCreateRequest, { entry: DiaryEntryView }>(claimId, 'diary', (r, k) =>
    post('diary/create', r, k),
  );

export const useCompleteDiary = (claimId: string) =>
  useListCommand<{ diaryId: string }, { entry: DiaryEntryView }>(claimId, 'diary', (r, k) =>
    post('diary/complete', r, k),
  );

export const useSendMessage = (claimId: string) =>
  useListCommand<ConversationSendRequest, { message: ConversationMessageView }>(
    claimId,
    'conversation',
    (r, k) => post('conversations/send', r, k),
  );

export const useScheduleMessage = (claimId: string) =>
  useListCommand<ConversationScheduleRequest, { message: ConversationMessageView }>(
    claimId,
    'conversation',
    (r, k) => post('conversations/schedule', r, k),
  );

/** clm.Fraud.score: an explicit action (it can open an SIU case), never fired on page load. */
export function useScoreFraud(claimId: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ key }: { key: string }) =>
      post<FraudScoreResponse>('fraud/score', { claimId }, key),
    onSuccess: () => client.invalidateQueries({ queryKey: ['clm', 'claim', claimId] }),
  });
}

export function useConcludeSiu(claimId: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ request, key }: { request: SiuConcludeRequest; key: string }) =>
      post<SiuConcludeResponse>('siu/conclude', request, key),
    onSuccess: () => client.invalidateQueries({ queryKey: ['clm', 'claim', claimId] }),
  });
}
