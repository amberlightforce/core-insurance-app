import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Pol } from '../../../api/generated/pol';

const base = '/api/pol/v1/renewal-runs';

export type RenewalRun = Pol['schemas']['RenewalRunView'];
export type RenewalRunItem = Pol['schemas']['RenewalRunItemView'];
export type RenewalRunStatus = RenewalRun['status'];
export type RenewalItemOutcome = Pol['schemas']['RenewalRunItemOutcome'];
export type RenewalRunStartRequest = Pol['schemas']['RenewalRunStartRequest'];

/** The generated list type is a plain array wrapper; this is the real shape. */
export interface RenewalRunList {
  items: RenewalRun[];
}

/** How often a RUNNING run is re-read. */
export const pollMs = 3000;

/** pol.RenewalRun.list: the newest 20 runs of the legal entity (counters, no items). */
export function useRenewalRuns() {
  return useQuery({
    queryKey: ['pol', 'renewal-runs'],
    queryFn: ({ signal }) => apiRequest<RenewalRunList>(base, { signal }),
  });
}

/** pol.RenewalRun.get: one run with its items (failed first). Re-read every few seconds while it is RUNNING. */
export function useRenewalRun(runId: string | undefined) {
  return useQuery({
    queryKey: ['pol', 'renewal-runs', runId],
    enabled: runId !== undefined,
    queryFn: ({ signal }) =>
      apiRequest<RenewalRun>(`${base}/${encodeURIComponent(runId ?? '')}`, { signal }),
    refetchInterval: (query) => (query.state.data?.status === 'RUNNING' ? pollMs : false),
  });
}

/** The union of the start, pause and retry-item request bodies. */
interface RunBody extends RenewalRunStartRequest {
  runId?: string;
  itemId?: string;
}

function useRunCommand(path: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ body, key }: { body: RunBody; key: string }) =>
      apiRequest<{ run: RenewalRun }>(`${base}/${path}`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: ({ run }) => {
      client.setQueryData(['pol', 'renewal-runs', run.runId], run);
      return client.invalidateQueries({ queryKey: ['pol', 'renewal-runs'] });
    },
  });
}

/** pol.RenewalRun.start: queues a run, or with `resumeRunId` continues a paused one (no other field is read then). */
export const useStartRun = () => useRunCommand('start');

/** pol.RenewalRun.pause: the worker stops after the chunk it is on. */
export const usePauseRun = () => useRunCommand('pause');

/** pol.RenewalRun.retryItem: a FAILED item goes back to PENDING and the run to RUNNING. */
export const useRetryItem = () => useRunCommand('retry-item');
