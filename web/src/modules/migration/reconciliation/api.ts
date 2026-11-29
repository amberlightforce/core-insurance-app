import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Mig } from '../../../api/generated/mig';

/**
 * Reconciliation and wave sign-off (BO-MIG-10/11). The server compares the legacy control totals with the core,
 * decides what is a variance, who may waive it, and enforces the signatories and maker ≠ checker (SIGNOFF-SOD).
 * The browser sends the scope, ids, keys and reasons.
 */
type Schemas = Mig['schemas'];

export type ReconReport = Schemas['ReconReport'];
export type ReconResult = Schemas['ReconResult'];
export type ReconControlTotal = Schemas['ReconControlTotal'];
export type SignoffStatus = Schemas['SignoffStatus'];
export type SignoffSignatory = Schemas['SignoffSignatory'];
export type Signatory = SignoffSignatory['signatory'];

export const signatories = ['FINANCE_CONTROLLER', 'COMPLIANCE_OFFICER', 'MIGRATION_LEAD'] as const;
export const reconStatuses = ['MATCH', 'VARIANCE', 'MISSING_CORE', 'MISSING_LEGACY'] as const;

const root = '/api/mig/v1';
export const defaultScope = 'default';

/** The latest run of a scope; a scope that was never run answers 404 (no data yet, not a failure). */
export function useReconResults(scope: string) {
  return useQuery({
    queryKey: ['mig', 'recon', scope],
    retry: false,
    queryFn: ({ signal }) =>
      apiRequest<ReconReport>(`${root}/reconciliation/results`, { signal, query: { scope } }),
  });
}

export function useSignoffStatus(scope: string) {
  return useQuery({
    queryKey: ['mig', 'signoff', scope],
    retry: false,
    queryFn: ({ signal }) =>
      apiRequest<SignoffStatus>(`${root}/signoff/status`, { signal, query: { scope } }),
  });
}

export type ReconCommand =
  | { action: 'run'; body: { scope: string } }
  | { action: 'load'; body: { scope: string; totals: ReconControlTotal[] } }
  | { action: 'waive'; body: { runId: string; varianceKeys: string[]; reason: string } };

const paths = {
  run: `${root}/reconciliation/run`,
  load: `${root}/reconciliation/control-totals/load`,
  waive: `${root}/signoff/waive`,
} as const;

/** mig.Recon.run / loadControlTotals and mig.Signoff.waive. One Idempotency-Key per user action. */
export function useReconCommand(scope: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ command, key }: { command: ReconCommand; key: string }) =>
      apiRequest<unknown>(paths[command.action], {
        method: 'POST',
        body: command.body,
        idempotencyKey: key,
      }),
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: ['mig', 'recon', scope] });
      void client.invalidateQueries({ queryKey: ['mig', 'signoff', scope] });
    },
  });
}

export type SignoffCommand =
  | { action: 'request'; body: { scope: string } }
  | {
      action: 'approve' | 'reject';
      body: { signoffId: string; signatory: Signatory; comment?: string };
    };

/** mig.Signoff.request / approve / reject. */
export function useSignoffCommand(scope: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ command, key }: { command: SignoffCommand; key: string }) =>
      apiRequest<SignoffStatus>(`${root}/signoff/${command.action}`, {
        method: 'POST',
        body: command.body,
        idempotencyKey: key,
      }),
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: ['mig', 'signoff', scope] });
      void client.invalidateQueries({ queryKey: ['mig', 'wave'] });
    },
  });
}
