import { useQuery } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components } from '../../../api/generated/pol';

type Schemas = components['schemas'];

/** Contract types of the lifecycle commands (generated from pol.yaml). */
export type StatusModelGetResponse = Schemas['StatusModelGetResponse'];
export type ReinstatementCreateRequest = Schemas['ReinstatementCreateRequest'];
export type SuspensionCreateRequest = Schemas['SuspensionCreateRequest'];
export type ReactivationCreateRequest = Schemas['ReactivationCreateRequest'];
export type CancellationScheduleRequest = Schemas['CancellationScheduleRequest'];
export type CancellationScheduleResponse = Schemas['CancellationScheduleResponse'];
export type CancellationRescindRequest = Schemas['CancellationRescindRequest'];
export type RenewalDeclineRequest = Schemas['RenewalDeclineRequest'];
export type RenewalDeclineResponse = Schemas['RenewalDeclineResponse'];
export type RenewalNonRenewRequest = Schemas['RenewalNonRenewRequest'];
export type RenewalNonRenewResponse = Schemas['RenewalNonRenewResponse'];

const base = '/api/pol/v1';

/** pol.StatusModel.get: the canonical state tables. The policy file reads its term transitions from here. */
export function useStatusModel() {
  return useQuery({
    queryKey: ['pol', 'status-model'],
    staleTime: 10 * 60_000,
    retry: false,
    queryFn: ({ signal }) =>
      apiRequest<StatusModelGetResponse>(`${base}/status-model/get`, { signal }),
  });
}

const post = <T>(path: string, body: unknown, key: string, dryRun = false) =>
  apiRequest<T>(`${base}${path}`, {
    method: 'POST',
    body,
    idempotencyKey: key,
    ...(dryRun ? { query: { dryRun: true } } : {}),
  });

/** Every command takes the Idempotency-Key of the user action; dryRun runs the checks and rolls everything back. */
export const reinstate = (request: ReinstatementCreateRequest, key: string, dryRun = false) =>
  post<{ jobId?: string }>('/reinstatements', request, key, dryRun);

export const suspend = (request: SuspensionCreateRequest, key: string, dryRun = false) =>
  post<{ jobId?: string }>('/suspensions', request, key, dryRun);

export const reactivate = (request: ReactivationCreateRequest, key: string, dryRun = false) =>
  post<{ jobId?: string }>('/reactivations', request, key, dryRun);

export const scheduleCancellation = (
  request: CancellationScheduleRequest,
  key: string,
  dryRun = false,
) => post<CancellationScheduleResponse>('/cancellations/schedule', request, key, dryRun);

export const rescindCancellation = (request: CancellationRescindRequest, key: string) =>
  post<{ jobId: string; state: string }>('/cancellations/rescind', request, key);

export const declineRenewal = (request: RenewalDeclineRequest, key: string) =>
  post<RenewalDeclineResponse>('/renewals/decline', request, key);

export const nonRenew = (request: RenewalNonRenewRequest, key: string) =>
  post<RenewalNonRenewResponse>('/renewals/non-renew', request, key);

/*
 * The scheduled cancellation id is returned once, by schedule; no read serves it yet, so the browser remembers it per
 * policy for rescind. TODO(hardening): expose the open scheduled cancellation on pol.Policy.get.
 */
const scheduledKey = (policyId: string) => `pol.scheduledCancellation.${policyId}`;

export function rememberScheduledCancellation(policyId: string, jobId: string): void {
  try {
    localStorage.setItem(scheduledKey(policyId), jobId);
  } catch {
    /* storage unavailable: the id can be typed in */
  }
}

export function recallScheduledCancellation(policyId: string): string {
  try {
    return localStorage.getItem(scheduledKey(policyId)) ?? '';
  } catch {
    return '';
  }
}

export function forgetScheduledCancellation(policyId: string): void {
  try {
    localStorage.removeItem(scheduledKey(policyId));
  } catch {
    /* nothing to forget */
  }
}
