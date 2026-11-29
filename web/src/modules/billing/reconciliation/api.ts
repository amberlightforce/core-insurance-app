import { useMutation } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Bil } from '../../../api/generated/bil';

const base = '/api/bil/v1';

export type ReconciliationBankRequest = Bil['schemas']['ReconciliationBankRequest'];
export type ReconciliationBankResponse = Bil['schemas']['ReconciliationBankResponse'];
export type BankStatementView = Bil['schemas']['BankStatementView'];
export type BankStatementLineView = Bil['schemas']['BankStatementLineView'];
export type BankReconciliationBreak = Bil['schemas']['BankReconciliationBreak'];
export type ReconciliationInvariantsRequest = Bil['schemas']['ReconciliationInvariantsRequest'];
export type ReconciliationInvariantsResponse = Bil['schemas']['ReconciliationInvariantsResponse'];
export type InvariantResult = Bil['schemas']['InvariantResult'];

export const statementFormats = ['CAMT053', 'CSV'] as const;
export type StatementFormat = (typeof statementFormats)[number];

/** bil.Reconciliation.bank: the same statement again returns the first import unchanged (duplicate = true). */
export function importBankStatement(request: ReconciliationBankRequest, idempotencyKey: string) {
  return apiRequest<ReconciliationBankResponse>(`${base}/reconciliation/bank`, {
    method: 'POST',
    body: request,
    idempotencyKey,
  });
}

/** bil.Reconciliation.invariants: read-only (a POST because of the body), so no idempotency key. */
export function runInvariants(request: ReconciliationInvariantsRequest) {
  return apiRequest<ReconciliationInvariantsResponse>(`${base}/reconciliation/invariants`, {
    method: 'POST',
    body: request,
  });
}

export function useImportStatement(onDone: (response: ReconciliationBankResponse) => void) {
  return useMutation({
    mutationFn: ({ request, key }: { request: ReconciliationBankRequest; key: string }) =>
      importBankStatement(request, key),
    onSuccess: onDone,
  });
}

export function useRunInvariants(onDone: (response: ReconciliationInvariantsResponse) => void) {
  return useMutation({
    mutationFn: (request: ReconciliationInvariantsRequest) => runInvariants(request),
    onSuccess: onDone,
  });
}
