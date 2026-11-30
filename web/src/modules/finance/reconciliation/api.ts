import { today } from '@internationalized/date';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Fin } from '../../../api/generated/fin';
import type { ClosePeriodView } from '../ops/types';

const base = '/api/fin/v1';

export type ReconBreak = Fin['schemas']['ReconBreakView'];
export type ReconRun = Fin['schemas']['ReconRunView'];
export type ReconDefinition = Fin['schemas']['ReconDefinitionView'];
export type ReconCurrencyTotal = Fin['schemas']['ReconCurrencyTotal'];
export type ReconciliationDetail = Fin['schemas']['ReconciliationDetailResponse'];
/** The generated page intersects `items: unknown[]` with the typed list, which breaks `.find`; this is the real shape. */
export interface ReconciliationBreaksPage {
  items: ReconBreak[];
  nextCursor: string | null;
}
export type BreakState = ReconBreak['state'];

export const periodPattern = /^\d{4}-(0[1-9]|1[0-2])$/;

/** The current accounting month in Athens, yyyy-MM. */
export function currentMonth(): string {
  const d = today('Europe/Athens');
  return `${String(d.year)}-${String(d.month).padStart(2, '0')}`;
}

/** fin.Reconciliation.detail: every definition of the month with its latest run, and the run history of one definition. */
export function useReconDetail(period: string, definition: string) {
  return useQuery({
    queryKey: ['fin', 'recon', 'detail', period, definition],
    enabled: periodPattern.test(period),
    queryFn: ({ signal }) =>
      apiRequest<ReconciliationDetail>(`${base}/reconciliation/detail`, {
        query: { period, definition: definition || undefined },
        signal,
      }),
  });
}

export interface BreakFilter {
  period: string;
  definition: string;
  state: BreakState | '';
}

/** fin.Reconciliation.breaks. TODO(hardening): page through the cursor; the screen shows the first 200. */
export function useReconBreaks(filter: BreakFilter, enabled = true) {
  return useQuery({
    queryKey: ['fin', 'recon', 'breaks', filter.period, filter.definition, filter.state],
    enabled,
    queryFn: ({ signal }) =>
      apiRequest<ReconciliationBreaksPage>(`${base}/reconciliation/breaks`, {
        query: {
          period: filter.period || undefined,
          definition: filter.definition || undefined,
          state: filter.state || undefined,
          limit: 200,
        },
        signal,
      }),
  });
}

function useInvalidateRecon() {
  const client = useQueryClient();
  return () => {
    void client.invalidateQueries({ queryKey: ['fin', 'recon'] });
    void client.invalidateQueries({ queryKey: ['fin', 'periods'] });
    void client.invalidateQueries({ queryKey: ['fin', 'close-tasks'] });
  };
}

/** fin.Reconciliation.run: one definition, or every definition when none is named. A rerun adds a run. */
export function useRunRecon() {
  const invalidate = useInvalidateRecon();
  return useMutation({
    mutationFn: ({ body, key }: { body: { period: string; definition?: string }; key: string }) =>
      apiRequest<{ runs: ReconRun[] }>(`${base}/reconciliation/run`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: invalidate,
  });
}

/** fin.Reconciliation.match: explains and clears one OPEN break by hand, with a reason. */
export function useMatchBreak() {
  const invalidate = useInvalidateRecon();
  return useMutation({
    mutationFn: ({ body, key }: { body: { breakId: string; reason: string }; key: string }) =>
      apiRequest<{ break: ReconBreak }>(`${base}/reconciliation/match`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: invalidate,
  });
}

/** fin.Close.acceptBreak: accepts the open breaks of the month for the close (signs off the RECONCILIATIONS task). */
export function useAcceptBreaks() {
  const invalidate = useInvalidateRecon();
  return useMutation({
    mutationFn: ({ body, key }: { body: { period: string; reason: string }; key: string }) =>
      apiRequest<ClosePeriodView>(`${base}/close/accept-break`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: invalidate,
  });
}
