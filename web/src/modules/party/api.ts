import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest, isApiError } from '../../api/client';
import type {
  PartyCreateRequest,
  PartyCreateResponse,
  LocationAddRequest,
  LocationRemoveRequest,
  LocationResponse,
  LocationUpdateRequest,
  PartyGetResponse,
  PartyUpdateRequest,
  PartyUpdateResponse,
  PartySearchCriteria,
  PartySearchPage,
} from '../../api/types';

const base = '/api/pty/v1/parties';

/** pty.Party.searchByCriteria: names, identifiers and the single search box travel in the body (D-SLC-05). */
export function searchParties(criteria: PartySearchCriteria, signal?: AbortSignal) {
  return apiRequest<PartySearchPage>(`${base}/search`, {
    method: 'POST',
    body: criteria,
    query: { limit: 25 },
    ...(signal ? { signal } : {}),
  });
}

export function useSearchParties() {
  return useMutation({ mutationFn: (criteria: PartySearchCriteria) => searchParties(criteria) });
}

/** pty.Party.create (a command: Idempotency-Key). */
export function createParty(request: PartyCreateRequest, idempotencyKey: string) {
  return apiRequest<PartyCreateResponse>(base, { method: 'POST', body: request, idempotencyKey });
}

/** pty.Party.get: personal (P2) values come masked. */
export function useParty(partyId: string) {
  return useQuery({
    queryKey: ['party', partyId],
    queryFn: ({ signal }) =>
      apiRequest<PartyGetResponse>(`${base}/${encodeURIComponent(partyId)}`, { signal }),
  });
}

/** pty.Party.get with `revealPurpose`: an audited, unmasked read. A mutation, never cached or retried silently. */
export function useRevealParty(partyId: string) {
  return useMutation({
    mutationFn: (purpose: string) =>
      apiRequest<PartyGetResponse>(`${base}/${encodeURIComponent(partyId)}`, {
        query: { revealPurpose: purpose },
      }),
  });
}

/** Purposes offered for an audited reveal (codes match `^[A-Z][A-Z0-9_]{0,63}$`; labels are in the i18n files). */
export const revealPurposes = [
  'CUSTOMER_SERVICE',
  'UNDERWRITING',
  'CLAIMS_HANDLING',
  'COMPLIANCE_REVIEW',
  'DATA_SUBJECT_REQUEST',
] as const;

/** A write that lost a race (PTY-ERR-STALE) reloads the party so the next attempt carries the current version. */
function useRefreshParty(partyId: string) {
  const client = useQueryClient();
  return () => client.invalidateQueries({ queryKey: ['party', partyId] });
}

/** pty.Party.update (a command: Idempotency-Key, optimistic `expectedRecordVersion`). */
export function useUpdateParty(partyId: string) {
  const refresh = useRefreshParty(partyId);
  return useMutation({
    mutationFn: ({ request, key }: { request: PartyUpdateRequest; key: string }) =>
      apiRequest<PartyUpdateResponse>(`${base}/${encodeURIComponent(partyId)}`, {
        method: 'PATCH',
        body: request,
        idempotencyKey: key,
      }),
    onSuccess: () => refresh(),
    onError: (error) => {
      if (isStale(error)) void refresh();
    },
  });
}

const locations = '/api/pty/v1/locations';

/** pty.Location.add: one address or one contact point, effective-dated. */
export function useAddLocation(partyId: string) {
  const refresh = useRefreshParty(partyId);
  return useMutation({
    mutationFn: ({ request, key }: { request: LocationAddRequest; key: string }) =>
      apiRequest<LocationResponse>(`${locations}/add`, {
        method: 'POST',
        body: request,
        idempotencyKey: key,
      }),
    onSuccess: () => refresh(),
    onError: (error) => {
      if (isStale(error)) void refresh();
    },
  });
}

/** pty.Location.update: replaces the current address or contact point (history is kept). */
export function useUpdateLocation(partyId: string) {
  const refresh = useRefreshParty(partyId);
  return useMutation({
    mutationFn: ({
      locationId,
      request,
      key,
    }: {
      locationId: string;
      request: LocationUpdateRequest;
      key: string;
    }) =>
      apiRequest<LocationResponse>(`${locations}/${encodeURIComponent(locationId)}`, {
        method: 'PATCH',
        body: request,
        idempotencyKey: key,
      }),
    onSuccess: () => refresh(),
    onError: (error) => {
      if (isStale(error)) void refresh();
    },
  });
}

/** pty.Location.remove: ends an address or contact point from a date; the history is kept. */
export function useRemoveLocation(partyId: string) {
  const refresh = useRefreshParty(partyId);
  return useMutation({
    mutationFn: ({ request, key }: { request: LocationRemoveRequest; key: string }) =>
      apiRequest<unknown>(`${locations}/remove`, {
        method: 'POST',
        body: request,
        idempotencyKey: key,
      }),
    onSuccess: () => refresh(),
    onError: (error) => {
      if (isStale(error)) void refresh();
    },
  });
}

export const isStale = (error: unknown) => isApiError(error) && error.code === 'PTY-ERR-STALE';
