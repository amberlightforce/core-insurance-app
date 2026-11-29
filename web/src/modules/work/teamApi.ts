import { useMutation, useQueries, useInfiniteQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../api/client';
import { useDevSession } from '../../dev-auth/devAuth';
import { taskKeys, type Task } from './api';

const wrk = '/api/wrk/v1';

/** True for the roles WRK treats as supervisors (Staff.*Manager and Platform.Admin): the API refuses the rest. */
export function useIsSupervisor(): boolean {
  const roles = useDevSession()?.user.roles ?? [];
  return roles.some(
    (r) => r === 'Platform.Admin' || (r.startsWith('Staff.') && r.endsWith('Manager')),
  );
}

/** Team-wide open tasks of one queue (all queues when undefined), optionally only the breached ones. */
export function useTeamTasks(queue: string | undefined, breachedOnly: boolean, enabled = true) {
  const filters = [
    'scope:team',
    'state:OPEN',
    ...(queue ? [`queue:${queue}`] : []),
    ...(breachedOnly ? ['overdue:true'] : []),
  ].join(',');
  return useInfiniteQuery({
    queryKey: taskKeys.list('team', 'OPEN', `supervisor:${filters}`),
    enabled,
    initialPageParam: null as string | null,
    queryFn: ({ signal, pageParam }) =>
      apiRequest<{ items: { activity?: unknown }[]; nextCursor?: string | null }>(
        `${wrk}/activities`,
        {
          query: { filters, limit: 50, ...(pageParam ? { cursor: pageParam } : {}) },
          signal,
        },
      ),
    getNextPageParam: (last) => last.nextCursor ?? undefined,
    select: (data) => ({
      tasks: data.pages.flatMap((page) => page.items.map((item) => item.activity as Task)),
    }),
  });
}

export type BulkTarget = { type: 'USER' | 'QUEUE'; id: string } | 'rules';

export interface BulkItemResult {
  id: string;
  outcome: 'REASSIGNED' | 'FAILED';
  code?: string | null;
  detail?: string | null;
  assignee?: { type: string; id: string } | null;
}

export interface BulkResults {
  requested: number;
  reassigned: number;
  failed: number;
  results: BulkItemResult[];
}

/** wrk.Activity.bulkReassign (at most 100 ids). A dry run returns the same per-activity preview and changes nothing. */
export function useBulkReassign() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (args: {
      ids: string[];
      target: BulkTarget;
      reason: string;
      dryRun: boolean;
      key: string;
    }) => {
      const response = await apiRequest<{ results: BulkResults }>(
        `${wrk}/activities/bulk-reassign`,
        {
          method: 'POST',
          body: {
            selection: { ids: args.ids },
            ...(args.target === 'rules' ? { rules: true } : { target: args.target }),
            reason: args.reason,
          },
          query: args.dryRun ? { dryRun: true } : {},
          idempotencyKey: args.key,
        },
      );
      return response.results;
    },
    onSuccess: (_data, args) =>
      args.dryRun ? undefined : client.invalidateQueries({ queryKey: taskKeys.all }),
  });
}

export interface SimulatedRouting {
  patternCode: string;
  target?: { type: string; id: string };
  rulePath?: { rule: string; outcome: string }[];
  rejectedCandidates?: { userId: string; reason: string }[];
}

/** wrk.Assignment.simulate for each pattern: where the assignment rules would put a new task of it. */
export function useSimulateRouting(patternCodes: string[], enabled: boolean) {
  return useQueries({
    queries: patternCodes.map((patternCode) => ({
      queryKey: ['wrk', 'simulate', patternCode] as const,
      enabled,
      retry: false,
      staleTime: 30_000,
      queryFn: async ({ signal }: { signal: AbortSignal }): Promise<SimulatedRouting> => ({
        patternCode,
        ...(await apiRequest<Omit<SimulatedRouting, 'patternCode'>>(`${wrk}/assignments/simulate`, {
          method: 'POST',
          body: { draftActivity: { patternCode } },
          idempotencyKey: crypto.randomUUID(),
          signal,
        })),
      }),
    })),
  });
}
