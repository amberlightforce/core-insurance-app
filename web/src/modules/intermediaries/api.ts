import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../api/client';
import type {
  IntermediaryCreateRequest,
  IntermediaryCreateResponse,
  IntermediaryGetResponse,
  IntermediarySuspendRequest,
  IntermediarySuspendResponse,
  IntermediaryTerminateRequest,
  IntermediaryTerminateResponse,
  IntermediaryUpdateRequest,
  IntermediaryUpdateResponse,
  ProducerCodeSearchPage,
} from '../../api/types';

const base = '/api/pty/v1/intermediaries';

export interface IntermediaryCriteria {
  code: string;
  name: string;
}

/** pty.ProducerCode.searchByCriteria: the intermediaries list (one row per producer code); names travel in the body. */
export function useIntermediaries(criteria: IntermediaryCriteria) {
  return useQuery({
    queryKey: ['intermediaries', criteria],
    queryFn: ({ signal }) =>
      apiRequest<ProducerCodeSearchPage>('/api/pty/v1/producer-codes/search', {
        method: 'POST',
        body: {
          ...(criteria.code ? { code: criteria.code } : {}),
          ...(criteria.name ? { name: criteria.name } : {}),
        },
        // TODO(hardening): cursor paging; the list shows the first 200 producer codes.
        query: { limit: 200 },
        signal,
      }),
  });
}

/** pty.Intermediary.get: carries the record version the lifecycle commands expect. */
export function useIntermediary(intermediaryId: string | null | undefined) {
  return useQuery({
    queryKey: ['intermediary', intermediaryId],
    enabled: Boolean(intermediaryId),
    queryFn: ({ signal }) =>
      apiRequest<IntermediaryGetResponse>(`${base}/${encodeURIComponent(intermediaryId ?? '')}`, {
        signal,
      }),
  });
}

/** pty.Intermediary.create (a command: Idempotency-Key). */
export function createIntermediary(request: IntermediaryCreateRequest, key: string) {
  return apiRequest<IntermediaryCreateResponse>(base, {
    method: 'POST',
    body: request,
    idempotencyKey: key,
  });
}

/** After a lifecycle command the response is the new truth: cache it and refresh the lists. */
function useAfterWrite(intermediaryId: string) {
  const client = useQueryClient();
  return (response: IntermediaryGetResponse) => {
    client.setQueryData(['intermediary', intermediaryId], response);
    void client.invalidateQueries({ queryKey: ['intermediaries'] });
  };
}

/** pty.Intermediary.update: Onboarding to Active. */
export function useActivateIntermediary(intermediaryId: string) {
  const after = useAfterWrite(intermediaryId);
  return useMutation({
    mutationFn: ({ request, key }: { request: IntermediaryUpdateRequest; key: string }) =>
      apiRequest<IntermediaryUpdateResponse>(`${base}/${encodeURIComponent(intermediaryId)}`, {
        method: 'PATCH',
        body: request,
        idempotencyKey: key,
      }),
    onSuccess: after,
  });
}

/** pty.Intermediary.suspend: validate then refuses the producer codes. */
export function useSuspendIntermediary(intermediaryId: string) {
  const after = useAfterWrite(intermediaryId);
  return useMutation({
    mutationFn: ({ request, key }: { request: IntermediarySuspendRequest; key: string }) =>
      apiRequest<IntermediarySuspendResponse>(`${base}/suspend`, {
        method: 'POST',
        body: request,
        idempotencyKey: key,
      }),
    onSuccess: after,
  });
}

/** pty.Intermediary.terminate: ends every producer code on the effective date. */
export function useTerminateIntermediary(intermediaryId: string) {
  const after = useAfterWrite(intermediaryId);
  return useMutation({
    mutationFn: ({ request, key }: { request: IntermediaryTerminateRequest; key: string }) =>
      apiRequest<IntermediaryTerminateResponse>(`${base}/terminate`, {
        method: 'POST',
        body: request,
        idempotencyKey: key,
      }),
    onSuccess: after,
  });
}
