import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Mig } from '../../../api/generated/mig';

/**
 * Rehearsal, cut-over and rollback plans (BO-MIG-12). The server orders the steps, reads the go/no-go from the
 * sign-off, reverses batches on rollback and insists on a dry run first; the browser sends ids and notes.
 */
type Schemas = Mig['schemas'];

export type CutoverPlan = Schemas['CutoverPlan'];
export type CutoverStep = Schemas['CutoverStep'];
export type CutoverRollbackOutcome = Schemas['CutoverRollbackOutcome'];
export type CutoverPlanRequest = Schemas['CutoverPlanRequest'];

const root = '/api/mig/v1/cutover';

export function useCutoverPlan(planId: string) {
  return useQuery({
    queryKey: ['mig', 'cutover', planId],
    queryFn: ({ signal }) =>
      apiRequest<CutoverPlan>(`${root}/${encodeURIComponent(planId)}`, { signal }),
  });
}

export function planCutover(body: CutoverPlanRequest, key: string) {
  return apiRequest<CutoverPlan>(`${root}/plan`, { method: 'POST', body, idempotencyKey: key });
}

export type CutoverCommand =
  | { action: 'start-step' | 'complete-step'; body: { planId: string; seq: number; note?: string } }
  | { action: 'rollback'; body: { planId: string; dryRun: boolean } };

/** mig.Cutover.startStep / completeStep / rollback; the plan the server returns replaces the cached one. */
export function useCutoverCommand(planId: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ command, key }: { command: CutoverCommand; key: string }) =>
      apiRequest<CutoverPlan>(`${root}/${command.action}`, {
        method: 'POST',
        body: command.body,
        idempotencyKey: key,
      }),
    onSuccess: (plan) => {
      client.setQueryData(['mig', 'cutover', planId], plan);
    },
  });
}

const recentKey = 'coreins.migration.recentCutovers';
export interface RecentPlan {
  planId: string;
  name: string;
  kind: string;
}

/** The API has no plan list: the screens remember the plans this browser planned or opened. */
export function readRecentPlans(): RecentPlan[] {
  try {
    const parsed: unknown = JSON.parse(localStorage.getItem(recentKey) ?? '[]');
    return Array.isArray(parsed) ? (parsed as RecentPlan[]).slice(0, 20) : [];
  } catch {
    return [];
  }
}

export function rememberPlan(plan: RecentPlan) {
  try {
    const next = [plan, ...readRecentPlans().filter((p) => p.planId !== plan.planId)].slice(0, 20);
    localStorage.setItem(recentKey, JSON.stringify(next));
  } catch {
    // Storage is a convenience only.
  }
}
