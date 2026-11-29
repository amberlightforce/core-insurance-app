import { useMutation, useQueries, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import { newIdempotencyKey } from '../../../api/idempotency';
import type {
  AccountSearchPage,
  CommunicationPreferenceResolveResponse,
  ConsentQueryPage,
  ConsentWithdrawRequest,
  ConsentWithdrawResponse,
  PartyRoleQueryPage,
  RelationshipQueryPage,
  VulnerabilityQueryPage,
  VulnerabilityRecordRequest,
  VulnerabilityRecordResponse,
  VulnerabilityRemoveRequest,
} from '../../../api/types';

const pty = '/api/pty/v1';
const pageSize = 100;

/** pty.PartyRole.query: the party's roles as of today (open and ended, with their periods). */
export function usePartyRoles(partyId: string) {
  return useQuery({
    queryKey: ['party', partyId, 'roles'],
    queryFn: ({ signal }) =>
      apiRequest<PartyRoleQueryPage>(`${pty}/party-roles/query`, {
        query: { partyId, limit: pageSize },
        signal,
      }),
  });
}

/** pty.Relationship.query: links from or to the party. */
export function usePartyRelationships(partyId: string) {
  return useQuery({
    queryKey: ['party', partyId, 'relationships'],
    queryFn: ({ signal }) =>
      apiRequest<RelationshipQueryPage>(`${pty}/relationships/query`, {
        query: { partyId, limit: pageSize },
        signal,
      }),
  });
}

/** pty.Account.search by party: the accounts the party holds or belongs to. */
export function usePartyAccounts(partyId: string) {
  return useQuery({
    queryKey: ['party', partyId, 'accounts'],
    queryFn: ({ signal }) =>
      apiRequest<AccountSearchPage>(`${pty}/accounts/search`, {
        query: { partyId, limit: pageSize },
        signal,
      }),
  });
}

/** pty.Consent.query: the current state per purpose and channel, or the whole history (newest first). */
export function usePartyConsents(partyId: string, includeHistory: boolean) {
  return useQuery({
    queryKey: ['party', partyId, 'consents', includeHistory],
    queryFn: ({ signal }) =>
      apiRequest<ConsentQueryPage>(`${pty}/consents/query`, {
        query: { partyId, includeHistory, limit: pageSize },
        signal,
      }),
  });
}

/** Purposes whose effective channel the consent tab resolves (pty.CommunicationPreference.resolve). */
export const resolvedPurposes = [
  'SERVICE_MESSAGES',
  'RENEWAL_NOTICES',
  'CLAIMS_UPDATES',
  'DOCUMENT_DELIVERY',
  'MARKETING',
] as const;

/** The effective channel, language and medium per purpose. A purpose that cannot be resolved is simply absent. */
export function useResolvedPreferences(partyId: string) {
  return useQueries({
    queries: resolvedPurposes.map((purpose) => ({
      queryKey: ['party', partyId, 'preference', purpose],
      queryFn: ({ signal }: { signal: AbortSignal }) =>
        apiRequest<CommunicationPreferenceResolveResponse>(
          `${pty}/communication-preferences/resolve`,
          {
            method: 'POST',
            body: { partyId, purpose },
            // A read that the API still routes as a command: a fresh key per read, nothing is changed.
            idempotencyKey: newIdempotencyKey(),
            signal,
          },
        ),
      retry: false,
    })),
  });
}

/** pty.Consent.withdraw (a command: Idempotency-Key). Takes effect at once; the history is kept. */
export function useWithdrawConsent(partyId: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ request, key }: { request: ConsentWithdrawRequest; key: string }) =>
      apiRequest<ConsentWithdrawResponse>(`${pty}/consents/withdraw`, {
        method: 'POST',
        body: request,
        idempotencyKey: key,
      }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['party', partyId] }),
  });
}

/** pty.Vulnerability.query: one row for the party (flag and handling rule codes; reasons are never carried). */
export function usePartyVulnerability(partyId: string) {
  return useQuery({
    queryKey: ['party', partyId, 'vulnerability'],
    queryFn: ({ signal }) =>
      apiRequest<VulnerabilityQueryPage>(`${pty}/vulnerabilities/query`, {
        query: { partyId, limit: 1 },
        signal,
      }),
  });
}

function useVulnerabilityMutation(partyId: string, action: 'record' | 'remove') {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({
      request,
      key,
    }: {
      request: VulnerabilityRecordRequest | VulnerabilityRemoveRequest;
      key: string;
    }) =>
      apiRequest<VulnerabilityRecordResponse>(`${pty}/vulnerabilities/${action}`, {
        method: 'POST',
        body: request,
        idempotencyKey: key,
      }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['party', partyId] }),
  });
}

/** pty.Vulnerability.record (a command): flags the party and sets the handling rules; repeating it is harmless. */
export const useRecordVulnerability = (partyId: string) =>
  useVulnerabilityMutation(partyId, 'record');

/** pty.Vulnerability.remove (a command): clears the flag. */
export const useRemoveVulnerability = (partyId: string) =>
  useVulnerabilityMutation(partyId, 'remove');
