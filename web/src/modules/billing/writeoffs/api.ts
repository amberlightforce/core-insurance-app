import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Bil } from '../../../api/generated/bil';

const base = '/api/bil/v1';

export type WriteOffView = Bil['schemas']['WriteOffView'];
export type WriteOffListResponse = Bil['schemas']['WriteOffListResponse'];
export type WriteOffProposeRequest = Bil['schemas']['WriteOffProposeRequest'];
export type WriteOffProposeResponse = Bil['schemas']['WriteOffProposeResponse'];
export type WriteOffDecideRequest = Bil['schemas']['WriteOffDecideRequest'];
export type WriteOffDecideResponse = Bil['schemas']['WriteOffDecideResponse'];
export type WriteOffPostRequest = Bil['schemas']['WriteOffPostRequest'];
export type WriteOffPostResponse = Bil['schemas']['WriteOffPostResponse'];
export type WriteOffPostingLine = Bil['schemas']['WriteOffPostingLine'];
export type WriteOffState = WriteOffView['state'];

export const writeOffStates: readonly WriteOffState[] = [
  'PROPOSED',
  'APPROVED',
  'REJECTED',
  'POSTED',
];

/** bil.WriteOff.list: newest first, optionally by state; the server caps the page (no cursor). */
export function useWriteOffs(state?: WriteOffState) {
  return useQuery({
    queryKey: ['bil', 'write-offs', state ?? 'all'],
    queryFn: ({ signal }) =>
      apiRequest<WriteOffListResponse>(`${base}/write-offs`, {
        query: { limit: 100, ...(state ? { state } : {}) },
        signal,
      }),
  });
}

export function proposeWriteOff(request: WriteOffProposeRequest, key: string) {
  return apiRequest<WriteOffProposeResponse>(`${base}/write-offs/propose`, {
    method: 'POST',
    body: request,
    idempotencyKey: key,
  });
}

export function decideWriteOff(request: WriteOffDecideRequest, key: string) {
  return apiRequest<WriteOffDecideResponse>(`${base}/write-offs/decide`, {
    method: 'POST',
    body: request,
    idempotencyKey: key,
  });
}

export function postWriteOff(request: WriteOffPostRequest, key: string) {
  return apiRequest<WriteOffPostResponse>(`${base}/write-offs/post`, {
    method: 'POST',
    body: request,
    idempotencyKey: key,
  });
}

/** One command mutation; the list is refreshed after it succeeds. */
export function useWriteOffMutation<TRequest, TResponse>(
  run: (request: TRequest, key: string) => Promise<TResponse>,
  onDone: (response: TResponse) => void,
) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ request, key }: { request: TRequest; key: string }) => run(request, key),
    onSuccess: (response) => {
      void client.invalidateQueries({ queryKey: ['bil', 'write-offs'] });
      onDone(response);
    },
  });
}
