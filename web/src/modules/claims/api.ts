import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest, isApiError } from '../../api/client';
import { athensToday } from '../quote/time';
import type {
  ApprovalDecideRequest,
  ApprovalDecideResponse,
  ApprovalGetResponse,
  ApprovalListPage,
  ApprovalView,
  ClaimCloseRequest,
  ClaimMergeRequest,
  ClaimMergeResponse,
  ClaimReopenRequest,
  ClaimReopenResponse,
  CoverageDecideRequest,
  CoverageDecideResponse,
  ExposureCloseRequest,
  ExposureCloseResponse,
  ExposureReopenRequest,
  ExposureReopenResponse,
  FnolSaveDraftRequest,
  FnolSaveDraftResponse,
  ClaimCloseResponse,
  ClaimGetResponse,
  ClaimPaymentView,
  ClaimSearchCriteria,
  ClaimSearchPage,
  ExposureCreateRequest,
  ExposureCreateResponse,
  FnolSubmitRequest,
  FnolSubmitResponse,
  FnolValidateResponse,
  FinancialsGetResponse,
  PayeeAccountCaptureRequest,
  PayeeAccountCaptureResponse,
  PayeeAccountListPage,
  PaymentListPage,
  PolicyGetResponse,
  PolicySearchPage,
  TransactionSetBuildRequest,
  TransactionSetBuildResponse,
  TransactionSetGetResponse,
  TransactionSetSubmitResponse,
} from '../../api/types';

const clm = '/api/clm/v1';

/** pol.Policy.searchByCriteria: the policy number travels in the POST body, never in a URL (D-SLC-05). */
export function searchPolicies(policyNumber: string, signal?: AbortSignal) {
  return apiRequest<PolicySearchPage>('/api/pol/v1/policies/search', {
    method: 'POST',
    body: { policyNumber },
    query: { limit: 5 },
    ...(signal ? { signal } : {}),
  });
}

/**
 * The coverages selected on a policy (pol.Policy.get, as of today): the codes an exposure can use. The own-damage
 * code is the selected one naming damage («OWN-DAMAGE» on the demo motor product), else none.
 */
export function usePolicyCoverages(policyId: string | null) {
  return useQuery({
    queryKey: ['pol', 'coverages', policyId],
    enabled: policyId !== null,
    queryFn: ({ signal }) =>
      apiRequest<PolicyGetResponse>(`/api/pol/v1/policies/${encodeURIComponent(policyId ?? '')}`, {
        query: { validAt: athensToday() },
        signal,
      }),
    select: (data) => {
      const codes = (data.riskTree?.coverages ?? [])
        .filter((c) => c.selected)
        .map((c) => c.coverageCode);
      return { codes, ownDamage: codes.find((c) => c.toUpperCase().includes('DAMAGE')) ?? null };
    },
  });
}

/** clm.Fnol.validate: a read, no Idempotency-Key. */
export function validateFnol(fnol: FnolSubmitRequest) {
  return apiRequest<FnolValidateResponse>(`${clm}/fnol/validate`, {
    method: 'POST',
    body: { fnol },
  });
}

/** clm.Fnol.submit (a command: Idempotency-Key per user action, reused on retry). */
export function submitFnol(fnol: FnolSubmitRequest, idempotencyKey: string) {
  return apiRequest<FnolSubmitResponse>(`${clm}/fnol/submit`, {
    method: 'POST',
    body: fnol,
    idempotencyKey,
  });
}

/** clm.Claim.searchByCriteria: claim and policy numbers travel in the body. */
export function searchClaims(criteria: ClaimSearchCriteria, signal?: AbortSignal) {
  return apiRequest<ClaimSearchPage>(`${clm}/claims/search`, {
    method: 'POST',
    body: criteria,
    query: { limit: 25 },
    ...(signal ? { signal } : {}),
  });
}

export function useClaim(claimId: string) {
  return useQuery({
    queryKey: ['clm', 'claim', claimId],
    queryFn: ({ signal }) =>
      apiRequest<ClaimGetResponse>(`${clm}/claims/${encodeURIComponent(claimId)}`, { signal }),
  });
}

export function useRefreshClaim(claimId: string) {
  const client = useQueryClient();
  return () => client.invalidateQueries({ queryKey: ['clm', 'claim', claimId] });
}

export function createExposure(request: ExposureCreateRequest, idempotencyKey: string) {
  return apiRequest<ExposureCreateResponse>(`${clm}/exposures`, {
    method: 'POST',
    body: request,
    idempotencyKey,
  });
}

export function closeClaim(request: ClaimCloseRequest, idempotencyKey: string) {
  return apiRequest<ClaimCloseResponse>(`${clm}/claims/close`, {
    method: 'POST',
    body: request,
    idempotencyKey,
  });
}

/** clm.PayeeAccount.capture: registers the account with BIL in the claim's context. The IBAN is in the body only. */
export function capturePayeeAccount(request: PayeeAccountCaptureRequest, idempotencyKey: string) {
  return apiRequest<PayeeAccountCaptureResponse>(`${clm}/payee-accounts/capture`, {
    method: 'POST',
    body: request,
    idempotencyKey,
  });
}

/** clm.TransactionSet.build. A dry run stores nothing (preview only). */
export function buildSet(
  request: TransactionSetBuildRequest,
  idempotencyKey: string,
  dryRun: boolean,
) {
  return apiRequest<TransactionSetBuildResponse>(`${clm}/transaction-sets/build`, {
    method: 'POST',
    body: request,
    idempotencyKey,
    ...(dryRun ? { query: { dryRun: true } } : {}),
  });
}

export function submitSet(setId: string, idempotencyKey: string) {
  return apiRequest<TransactionSetSubmitResponse>(`${clm}/transaction-sets/submit`, {
    method: 'POST',
    body: { setId },
    idempotencyKey,
  });
}

export function fetchSet(setId: string, signal?: AbortSignal) {
  return apiRequest<TransactionSetGetResponse>(
    `${clm}/transaction-sets/${encodeURIComponent(setId)}`,
    { ...(signal ? { signal } : {}) },
  );
}

/**
 * The transaction set and claim an approval request is about. CLM puts both ids in the request's diff
 * (`setId`, `claimId`); otherwise only the subject tells: a reserve approval's is «setId/authorityType/costType»,
 * a payment approval's is the payment (no set). Missing ids come back as null.
 */
export function approvalSetId(request: ApprovalView): string | null {
  const fromDiff = (request.diff as Record<string, unknown> | undefined)?.setId;
  if (typeof fromDiff === 'string') return fromDiff;
  const ref = request.objectRef;
  return ref.module === 'CLM' && ref.type === 'TransactionSet'
    ? (ref.id.split('/')[0] ?? null)
    : null;
}

export function approvalClaimId(request: ApprovalView): string | null {
  const fromDiff = (request.diff as Record<string, unknown> | undefined)?.claimId;
  return typeof fromDiff === 'string' ? fromDiff : null;
}

/** One transaction set; polled while it waits for approval (CLM applies the decisions from the worker). */
export function useTransactionSet(setId: string | null) {
  return useQuery({
    queryKey: ['clm', 'set', setId],
    enabled: setId !== null,
    queryFn: ({ signal }) =>
      apiRequest<TransactionSetGetResponse>(
        `${clm}/transaction-sets/${encodeURIComponent(setId ?? '')}`,
        { signal },
      ),
    refetchInterval: (query) => {
      const status = query.state.data?.set.status;
      return status === 'PENDING_APPROVAL' || status === 'SUBMITTED' ? 5000 : false;
    },
  });
}

export function useFinancials(claimId: string) {
  return useQuery({
    queryKey: ['clm', 'financials', claimId],
    queryFn: ({ signal }) =>
      apiRequest<FinancialsGetResponse>(`${clm}/financials/get`, {
        query: { claim: claimId },
        signal,
      }),
  });
}

export function usePayments(claimId: string) {
  return useQuery({
    queryKey: ['clm', 'payments', claimId],
    queryFn: ({ signal }) =>
      apiRequest<PaymentListPage>(`${clm}/claims/${encodeURIComponent(claimId)}/payments`, {
        signal,
      }),
    refetchInterval: (query) => {
      const items = (query.state.data?.items ?? []) as ClaimPaymentView[];
      const busy = items.some((p) =>
        ['PENDING', 'APPROVED', 'SUBMITTED', 'ISSUED'].includes(p.status),
      );
      return busy ? 5000 : false;
    },
  });
}

export function usePayeeAccounts(claimId: string) {
  return useQuery({
    queryKey: ['clm', 'payee-accounts', claimId],
    queryFn: ({ signal }) =>
      apiRequest<PayeeAccountListPage>(
        `${clm}/claims/${encodeURIComponent(claimId)}/payee-accounts`,
        { signal },
      ),
  });
}

/** Everything money-related on a claim changed (a set was submitted, an approval decided, an account captured). */
export function useRefreshMoney(claimId: string) {
  const client = useQueryClient();
  return () =>
    Promise.all([
      client.invalidateQueries({ queryKey: ['clm', 'financials', claimId] }),
      client.invalidateQueries({ queryKey: ['clm', 'payments', claimId] }),
      client.invalidateQueries({ queryKey: ['clm', 'set'] }),
      client.invalidateQueries({ queryKey: ['clm', 'claim', claimId] }),
      client.invalidateQueries({ queryKey: ['clm', 'payee-accounts', claimId] }),
    ]);
}

/** plt.Approval.list for one status (the inbox shows PendingApproval). */
export function useApprovals(status: string) {
  return useQuery({
    queryKey: ['plt', 'approvals', status],
    queryFn: ({ signal }) =>
      apiRequest<ApprovalListPage>('/api/plt/v1/approval', {
        query: { status, limit: 50 },
        signal,
      }),
  });
}

export function useApproval(requestId: string) {
  return useQuery({
    queryKey: ['plt', 'approval', requestId],
    queryFn: ({ signal }) =>
      apiRequest<ApprovalGetResponse>(`/api/plt/v1/approval/${encodeURIComponent(requestId)}`, {
        signal,
      }),
  });
}

/** plt.Approval.decide (a command). */
export function decideApproval(request: ApprovalDecideRequest, idempotencyKey: string) {
  return apiRequest<ApprovalDecideResponse>('/api/plt/v1/approval/decide', {
    method: 'POST',
    body: request,
    idempotencyKey,
  });
}

export function useRefreshApprovals() {
  const client = useQueryClient();
  return () => client.invalidateQueries({ queryKey: ['plt'] });
}

/** A write that lost a race (CLM-ERR-STALE) reloads the claim so the next attempt carries the current version. */
function refreshOnStale(error: unknown, refresh: () => unknown) {
  if (isApiError(error) && error.code === 'CLM-ERR-STALE') void refresh();
}

export function useCreateExposure(claimId: string) {
  const refresh = useRefreshClaim(claimId);
  return useMutation({
    mutationFn: ({ request, key }: { request: ExposureCreateRequest; key: string }) =>
      createExposure(request, key),
    onSuccess: () => refresh(),
    onError: (error) => {
      refreshOnStale(error, refresh);
    },
  });
}

export function useCloseClaim(claimId: string) {
  const refresh = useRefreshClaim(claimId);
  return useMutation({
    mutationFn: ({ request, key }: { request: ClaimCloseRequest; key: string }) =>
      closeClaim(request, key),
    onSuccess: () => refresh(),
    onError: (error) => {
      refreshOnStale(error, refresh);
    },
  });
}

/** One command mutation on a claim: reloads the claim after success and after a stale write. */
function useClaimCommand<TRequest, TResponse>(
  claimId: string,
  call: (request: TRequest, key: string) => Promise<TResponse>,
) {
  const refresh = useRefreshClaim(claimId);
  return useMutation({
    mutationFn: ({ request, key }: { request: TRequest; key: string }) => call(request, key),
    onSuccess: () => refresh(),
    onError: (error) => {
      refreshOnStale(error, refresh);
    },
  });
}

const post = <TResponse>(path: string, body: unknown, idempotencyKey: string) =>
  apiRequest<TResponse>(`${clm}/${path}`, { method: 'POST', body, idempotencyKey });

/** clm.Exposure.close. `expectedRecordVersion` is the claim's version (the claim row is locked). */
export function useCloseExposure(claimId: string) {
  return useClaimCommand<ExposureCloseRequest, ExposureCloseResponse>(claimId, (r, k) =>
    post('exposures/close', r, k),
  );
}

/** clm.Exposure.reopen (reason code mandatory). */
export function useReopenExposure(claimId: string) {
  return useClaimCommand<ExposureReopenRequest, ExposureReopenResponse>(claimId, (r, k) =>
    post('exposures/reopen', r, k),
  );
}

/** clm.Claim.reopen (authority CLM.REOPEN, reason code mandatory). */
export function useReopenClaim(claimId: string) {
  return useClaimCommand<ClaimReopenRequest, ClaimReopenResponse>(claimId, (r, k) =>
    post('claims/reopen', r, k),
  );
}

/** clm.Claim.merge: the duplicate closes with outcome DUPLICATE; refused while it carries money. */
export function useMergeClaim(claimId: string) {
  return useClaimCommand<ClaimMergeRequest, ClaimMergeResponse>(claimId, (r, k) =>
    post('claims/merge', r, k),
  );
}

/** clm.Coverage.decide: COVERED, DENIED or RESERVATION_OF_RIGHTS with a reason code. */
export function useDecideCoverage(claimId: string) {
  return useClaimCommand<CoverageDecideRequest, CoverageDecideResponse>(claimId, (r, k) =>
    post('coverage/decide', r, k),
  );
}

/** clm.Fnol.saveDraft: stores the encrypted draft (no claim number). Each autosave is its own action, so its own key. */
export function saveFnolDraft(request: FnolSaveDraftRequest) {
  return apiRequest<FnolSaveDraftResponse>(`${clm}/fnol/save-draft`, {
    method: 'POST',
    body: request,
    idempotencyKey: crypto.randomUUID(),
  });
}
