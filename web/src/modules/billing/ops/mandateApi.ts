import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import { newIdempotencyKey } from '../../../api/idempotency';
import type { components } from '../../../api/generated/bil';

const base = '/api/bil/v1';

export type MandateView = components['schemas']['MandateView'];
export type MandateStatus = MandateView['status'];
export type PaymentInstrumentView = components['schemas']['PaymentInstrumentView'];
export type PaymentInstrumentListItem = components['schemas']['PaymentInstrumentListItem'];
export type PaymentInstrumentAddResponse = components['schemas']['PaymentInstrumentAddResponse'];
export type VopResult = NonNullable<PaymentInstrumentAddResponse['vopResult']>;
export type PaymentPlanListResponse = components['schemas']['PaymentPlanListResponse'];
export type PaymentPlanChangeResponse = components['schemas']['PaymentPlanChangeResponse'];
export type BillingPreviewComputeResponse = components['schemas']['BillingPreviewComputeResponse'];

export const mandateStatuses: MandateStatus[] = ['DRAFT', 'ACTIVE', 'CANCELLED'];
export const paymentMethods = ['BANK_TRANSFER', 'CASHIER', 'DIRECT_DEBIT'] as const;

/** Cursor page of the mandate and instrument lists (the generated allOf envelope leaves `items` untyped). */
export interface Page<T> {
  items: T[];
  nextCursor: string | null;
  limit?: number;
}

/** Plan instance of an attached policy term (BillingOpsController `plan-instances`, billing-ops read; not in bil.yaml). */
export interface TermPlan {
  planInstanceId: string;
  termId: string;
  billingAccountId: string;
  policyNumber: string;
  termNumber: number;
  productCode: string;
  planCode: string;
  method: string;
  cancelledEffective?: string | null;
}

/** bil.Mandate.list: native and migrated mandates of the legal entity, newest first (IBAN masked). */
export function useMandates(filters: {
  search: string;
  status: string | null;
  accountId?: string;
}) {
  return useQuery({
    queryKey: ['bil', 'mandates', 'list', filters],
    queryFn: ({ signal }) =>
      apiRequest<Page<MandateView>>(`${base}/mandates`, {
        query: {
          limit: 100,
          ...(filters.search ? { search: filters.search } : {}),
          ...(filters.status ? { status: filters.status } : {}),
          ...(filters.accountId ? { billingAccountId: filters.accountId } : {}),
        },
        signal,
      }),
  });
}

/** bil.Mandate.get. */
export function useMandate(id: string) {
  return useQuery({
    queryKey: ['bil', 'mandates', 'get', id],
    queryFn: ({ signal }) =>
      apiRequest<{ mandate: MandateView }>(`${base}/mandates/${encodeURIComponent(id)}`, {
        signal,
      }),
    select: (r) => r.mandate,
  });
}

/** bil.PaymentInstrument.list: the masked instruments of one party. */
export function useInstruments(partyId: string | null) {
  return useQuery({
    queryKey: ['bil', 'instruments', partyId],
    enabled: !!partyId,
    queryFn: ({ signal }) =>
      apiRequest<Page<PaymentInstrumentListItem>>(`${base}/payment-instruments`, {
        query: { partyId: partyId ?? '', limit: 100 },
        signal,
      }),
  });
}

interface Keyed<T> {
  request: T;
  key: string;
}

function useCommand<TReq, TRes>(path: string, onDone?: (response: TRes) => void) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ request, key }: Keyed<TReq>) =>
      apiRequest<TRes>(`${base}${path}`, { method: 'POST', body: request, idempotencyKey: key }),
    onSuccess: (response) => {
      void client.invalidateQueries({ queryKey: ['bil'] });
      onDone?.(response);
    },
  });
}

/** bil.PaymentInstrument.add: the IBAN is sent once and never read back (the response carries the masked form). */
export const useAddInstrument = (onDone?: (r: PaymentInstrumentAddResponse) => void) =>
  useCommand<{ partyId: string; iban: string; holder: string }, PaymentInstrumentAddResponse>(
    '/payment-instruments/add',
    onDone,
  );
export const useRemoveInstrument = (onDone?: () => void) =>
  useCommand<{ instrumentId: string }, unknown>('/payment-instruments/remove', onDone);
export const useCreateMandate = (onDone?: (r: { mandate: MandateView }) => void) =>
  useCommand<{ billingAccountId: string; instrumentId: string }, { mandate: MandateView }>(
    '/mandates',
    onDone,
  );
export const useSignMandate = (onDone?: () => void) =>
  useCommand<
    { mandateId: string; signatureEvidenceId: string; signatureDate?: string },
    { mandate: MandateView }
  >('/mandates/sign', onDone);
export const useAmendMandate = (onDone?: () => void) =>
  useCommand<
    { mandateId: string; instrumentId: string; signatureEvidenceId: string },
    { mandate: MandateView }
  >('/mandates/amend', onDone);
export const useCancelMandate = (onDone?: () => void) =>
  useCommand<{ mandateId: string; reason?: string }, { mandate: MandateView }>(
    '/mandates/cancel',
    onDone,
  );

/** bil.PaymentPlan.list: the plans offered (the seed catalogue ignores the product parameters today). */
export function usePlanCatalogue(productCode: string) {
  return useQuery({
    queryKey: ['bil', 'plan-catalogue', productCode],
    queryFn: ({ signal }) =>
      apiRequest<PaymentPlanListResponse>(`${base}/payment-plans`, {
        query: { productVersion: 1, product: productCode, channel: 'STAFF' },
        signal,
      }),
  });
}

/** The plan instances of one billing account (current plan and method of each term). */
export function useTermPlans(accountId: string) {
  return useQuery({
    queryKey: ['bil', 'ops', 'term-plans', accountId],
    queryFn: ({ signal }) =>
      apiRequest<Page<TermPlan>>(`${base}/billing-ops/plan-instances`, {
        query: { limit: 100, billingAccountId: accountId },
        signal,
      }),
  });
}

/** bil.BillingPreview.compute: the schedule of a hypothetical plan on a bound term (read only). */
export function usePlanPreview() {
  return useMutation({
    mutationFn: (request: { termId: string; planCode: string; dueDay?: number }) =>
      apiRequest<BillingPreviewComputeResponse>(`${base}/billing-preview/compute`, {
        method: 'POST',
        body: request,
        // The API asks every POST for a key, also this read-only compute; each click is its own request.
        idempotencyKey: newIdempotencyKey(),
      }),
  });
}

/** bil.PaymentPlan.change: plan (while nothing is billed), method and due day of a term. */
export const useChangePlan = (onDone?: (r: PaymentPlanChangeResponse) => void) =>
  useCommand<
    { termId: string; planCode: string; method: string; dueDay?: number },
    PaymentPlanChangeResponse
  >('/payment-plans/change', onDone);
