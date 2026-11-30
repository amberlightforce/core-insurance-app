import { today } from '@internationalized/date';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Bil } from '../../../api/generated/bil';

const base = '/api/bil/v1';

export type AccountCurrentStatement = Bil['schemas']['AccountCurrentStatement'];
export type AccountCurrentItem = Bil['schemas']['AccountCurrentItem'];
export type AccountCurrentGetResponse = Bil['schemas']['AccountCurrentGetResponse'];
export type AccountCurrentListPage = Bil['schemas']['AccountCurrentListPage'];
export type AccountCurrentListItem = Bil['schemas']['AccountCurrentListItem'];
export type AccountCurrentDisputeRequest = Bil['schemas']['AccountCurrentDisputeRequest'];
export type AccountCurrentDisputeResponse = Bil['schemas']['AccountCurrentDisputeResponse'];

export type CommissionLine = Bil['schemas']['CommissionLine'];
export type CommissionStatement = Bil['schemas']['CommissionStatement'];
export type CommissionStatementsItem = Bil['schemas']['CommissionStatementsItem'];
export type CommissionStatementsPage = Bil['schemas']['CommissionStatementsPage'];
export type CommissionCalculateRequest = Bil['schemas']['CommissionCalculateRequest'];
export type CommissionCalculateResponse = Bil['schemas']['CommissionCalculateResponse'];
export type CommissionDisputeRequest = Bil['schemas']['CommissionDisputeRequest'];
export type CommissionDisputeResponse = Bil['schemas']['CommissionDisputeResponse'];
export type CommissionApproveRequest = Bil['schemas']['CommissionApproveRequest'];
export type CommissionApproveResponse = Bil['schemas']['CommissionApproveResponse'];
export type CommissionRunPaymentsRequest = Bil['schemas']['CommissionRunPaymentsRequest'];
export type CommissionRunPaymentsResponse = Bil['schemas']['CommissionRunPaymentsResponse'];
export type CommissionSimulateRequest = Bil['schemas']['CommissionSimulateRequest'];
export type CommissionSimulateResponse = Bil['schemas']['CommissionSimulateResponse'];

export interface AgencyFilter {
  producerCode: string;
  period: string;
}

/** The previous month, yyyy-MM: the month a billing clerk normally calculates. */
export function previousMonth(): string {
  const d = today('Europe/Athens').subtract({ months: 1 });
  return `${String(d.year)}-${String(d.month).padStart(2, '0')}`;
}

const periodPattern = /^\d{4}-(0[1-9]|1[0-2])$/;
export const isPeriod = (value: string) => periodPattern.test(value.trim());

function filterQuery(filter: AgencyFilter) {
  return {
    limit: 100,
    ...(filter.producerCode.trim() ? { producerCode: filter.producerCode.trim() } : {}),
    ...(isPeriod(filter.period) ? { period: filter.period.trim() } : {}),
  };
}

/** bil.AccountCurrent.list: one row per intermediary, month and currency. */
export function useAccountCurrents(filter: AgencyFilter) {
  return useQuery({
    queryKey: ['bil', 'account-currents', filter.producerCode.trim(), filter.period.trim()],
    queryFn: ({ signal }) =>
      apiRequest<AccountCurrentListPage>(`${base}/account-currents`, {
        query: filterQuery(filter),
        signal,
      }),
  });
}

/** bil.AccountCurrent.get: the statement and its collected items. The id may contain «~», so it is encoded. */
export function useAccountCurrent(statementId: string) {
  return useQuery({
    queryKey: ['bil', 'account-currents', 'detail', statementId],
    queryFn: ({ signal }) =>
      apiRequest<AccountCurrentGetResponse>(
        `${base}/account-currents/${encodeURIComponent(statementId)}`,
        { signal },
      ),
  });
}

export function disputeItems(request: AccountCurrentDisputeRequest, key: string) {
  return apiRequest<AccountCurrentDisputeResponse>(`${base}/account-currents/dispute`, {
    method: 'POST',
    body: request,
    idempotencyKey: key,
  });
}

/** bil.Commission.statements: statements with their calculation lines. */
export function useCommissionStatements(filter: AgencyFilter) {
  return useQuery({
    queryKey: ['bil', 'commission', 'statements', filter.producerCode.trim(), filter.period.trim()],
    queryFn: ({ signal }) =>
      apiRequest<CommissionStatementsPage>(`${base}/commission/statements`, {
        query: filterQuery(filter),
        signal,
      }),
  });
}

export function calculateCommission(request: CommissionCalculateRequest, key: string) {
  return apiRequest<CommissionCalculateResponse>(`${base}/commission/calculate`, {
    method: 'POST',
    body: request,
    idempotencyKey: key,
  });
}

export function disputeCommission(request: CommissionDisputeRequest, key: string) {
  return apiRequest<CommissionDisputeResponse>(`${base}/commission/dispute`, {
    method: 'POST',
    body: request,
    idempotencyKey: key,
  });
}

export function approveCommission(request: CommissionApproveRequest, key: string) {
  return apiRequest<CommissionApproveResponse>(`${base}/commission/approve`, {
    method: 'POST',
    body: request,
    idempotencyKey: key,
  });
}

export function runCommissionPayments(request: CommissionRunPaymentsRequest, key: string) {
  return apiRequest<CommissionRunPaymentsResponse>(`${base}/commission/run-payments`, {
    method: 'POST',
    body: request,
    idempotencyKey: key,
  });
}

export function simulateCommission(request: CommissionSimulateRequest, key: string) {
  return apiRequest<CommissionSimulateResponse>(`${base}/commission/simulate`, {
    method: 'POST',
    body: request,
    idempotencyKey: key,
  });
}

/** One command; the statement lists are refreshed after it succeeds. */
export function useAgencyMutation<TRequest, TResponse>(
  run: (request: TRequest, key: string) => Promise<TResponse>,
  onDone: (response: TResponse) => void,
) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ request, key }: { request: TRequest; key: string }) => run(request, key),
    onSuccess: (response) => {
      void client.invalidateQueries({ queryKey: ['bil', 'commission'] });
      void client.invalidateQueries({ queryKey: ['bil', 'account-currents'] });
      onDone(response);
    },
  });
}
