import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Clm } from '../../../api/generated/clm';

/**
 * Claim tracking watch list and the CAT event register (BO-CLM-08). Reads only plus declare/close of a CAT
 * event; every figure is derived by CLM from approved financials and shown as received.
 */
type S = Clm['schemas'];
export type ClaimTrackingView = S['ClaimTrackingView'];
export type CatEventView = S['CatEventView'];
export type CatEventAggregate = S['CatEventAggregate'];
export type CatEventTotals = S['CatEventTotals'];
export type CatEventDeclareRequest = S['CatEventDeclareRequest'];
export type CatEventCloseRequest = S['CatEventCloseRequest'];

const clm = '/api/clm/v1';

export interface TrackingFilter {
  status: 'OPEN' | 'CLOSED';
  claim?: string;
  catCode?: string;
  largeLoss?: boolean;
  minAgeDays?: number;
}

export function useTrackings(filter: TrackingFilter) {
  return useQuery({
    queryKey: ['clm', 'trackings', filter],
    queryFn: ({ signal }) =>
      apiRequest<{ items?: { trackingView: ClaimTrackingView }[] }>(`${clm}/claim-trackings`, {
        query: {
          limit: 100,
          status: filter.status,
          ...(filter.claim ? { claim: filter.claim } : {}),
          ...(filter.catCode ? { catCode: filter.catCode } : {}),
          ...(filter.largeLoss ? { largeLoss: true } : {}),
          ...(filter.minAgeDays !== undefined ? { minAgeDays: filter.minAgeDays } : {}),
        },
        signal,
      }),
  });
}

export function useCatEvents(status?: 'OPEN' | 'CLOSED') {
  return useQuery({
    queryKey: ['clm', 'cat-events', 'list', status ?? 'ALL'],
    queryFn: ({ signal }) =>
      apiRequest<{ events: CatEventView[] }>(`${clm}/cat-events`, {
        ...(status ? { query: { status } } : {}),
        signal,
      }),
  });
}

export function useCatAggregate() {
  return useQuery({
    queryKey: ['clm', 'cat-events', 'aggregate'],
    queryFn: ({ signal }) =>
      apiRequest<{ events: CatEventAggregate[] }>(`${clm}/cat-events/aggregate`, { signal }),
  });
}

// eslint-disable-next-line @typescript-eslint/no-unnecessary-type-parameters -- TRequest types the caller's request body
function useCatCommand<TRequest>(path: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ request, key }: { request: TRequest; key: string }) =>
      apiRequest<{ catEvent: CatEventView }>(`${clm}/${path}`, {
        method: 'POST',
        body: request,
        idempotencyKey: key,
      }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['clm', 'cat-events'] }),
  });
}

export const useDeclareCatEvent = () => useCatCommand<CatEventDeclareRequest>('cat-events');
export const useCloseCatEvent = () => useCatCommand<CatEventCloseRequest>('cat-events/close');
