import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Clm } from '../../../api/generated/clm';

/**
 * MTPL statutory offers and claims-history certificates (BO-CLM-17). The browser sends ids, dates and amounts;
 * clock states and legal status come from CLM and CMP and are shown as received.
 */
type S = Clm['schemas'];
export type StatutoryOfferView = S['StatutoryOfferView'];
export type StatutoryOfferIssueRequest = S['StatutoryOfferIssueRequest'];
export type StatutoryOfferRecordAcceptanceRequest = S['StatutoryOfferRecordAcceptanceRequest'];
export type StatutoryOfferRecordRepairAgreementRequest =
  S['StatutoryOfferRecordRepairAgreementRequest'];
export type CertificateView = S['CertificateView'];
export type CertificateClaimLine = S['CertificateClaimLine'];
export type CertificateRequestRequest = S['CertificateRequestRequest'];
export type ExposureClockView = S['ExposureClockView'];

const clm = '/api/clm/v1';

export function useStatutoryOffers(claimId: string) {
  return useQuery({
    queryKey: ['clm', 'offers', claimId],
    queryFn: ({ signal }) =>
      apiRequest<{ items?: StatutoryOfferView[] }>(
        `${clm}/claims/${encodeURIComponent(claimId)}/statutory-offers`,
        { signal },
      ),
  });
}

export interface CertificateFilter {
  party?: string;
  status?: string;
}

export function useCertificates(filter: CertificateFilter, enabled = true) {
  return useQuery({
    queryKey: ['clm', 'certificates', filter],
    enabled,
    queryFn: ({ signal }) =>
      apiRequest<{ items?: CertificateView[] }>(`${clm}/certificates`, {
        query: {
          limit: 100,
          ...(filter.party ? { party: filter.party } : {}),
          ...(filter.status ? { status: filter.status } : {}),
        },
        signal,
      }),
  });
}

const post = <TResponse>(path: string, body: unknown, idempotencyKey: string) =>
  apiRequest<TResponse>(`${clm}/${path}`, { method: 'POST', body, idempotencyKey });

/** One offer command: reloads the offers, the claim (clocks, exposure state) and money after success. */
// eslint-disable-next-line @typescript-eslint/no-unnecessary-type-parameters -- TRequest types the caller's request body
function useOfferCommand<TRequest>(claimId: string, path: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ request, key }: { request: TRequest; key: string }) =>
      post<{ offer: StatutoryOfferView }>(path, request, key),
    onSuccess: () =>
      Promise.all([
        client.invalidateQueries({ queryKey: ['clm', 'offers', claimId] }),
        client.invalidateQueries({ queryKey: ['clm', 'claim', claimId] }),
        client.invalidateQueries({ queryKey: ['clm', 'financials', claimId] }),
        client.invalidateQueries({ queryKey: ['clm', 'set'] }),
      ]),
  });
}

export const useIssueOffer = (claimId: string) =>
  useOfferCommand<StatutoryOfferIssueRequest>(claimId, 'statutory-offers/issue');
export const useRecordAcceptance = (claimId: string) =>
  useOfferCommand<StatutoryOfferRecordAcceptanceRequest>(
    claimId,
    'statutory-offers/record-acceptance',
  );
export const useRecordRepairAgreement = (claimId: string) =>
  useOfferCommand<StatutoryOfferRecordRepairAgreementRequest>(
    claimId,
    'statutory-offers/record-repair-agreement',
  );

/** request, assemble and issue of a certificate; every success reloads the certificate lists. */
// eslint-disable-next-line @typescript-eslint/no-unnecessary-type-parameters -- TRequest types the caller's request body
function useCertificateCommand<TRequest>(path: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ request, key }: { request: TRequest; key: string }) =>
      post<{ certificate: CertificateView }>(path, request, key),
    onSuccess: () => client.invalidateQueries({ queryKey: ['clm', 'certificates'] }),
  });
}

export const useRequestCertificate = () =>
  useCertificateCommand<CertificateRequestRequest>('certificates/request');
export const useAssembleCertificate = () =>
  useCertificateCommand<{ certificateId: string }>('certificates/assemble');
export const useIssueCertificate = () =>
  useCertificateCommand<{ certificateId: string; language?: 'el' | 'en' }>('certificates/issue');
