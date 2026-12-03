import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Pty } from '../../../api/generated/pty';

const base = '/api/pty/v1/screening';

export type ScreeningCase = Pty['schemas']['ScreeningCaseView'];
export type ScreeningStatus = ScreeningCase['status'];
export type ScreeningEvidence = ScreeningCase['evidence'][number];
export type ScreeningDecision = NonNullable<ScreeningCase['proposedDecision']>;
export type ScreeningDecideRequest = Pty['schemas']['ScreeningCaseDecideRequest'];

/** The generated page intersects `items: unknown[]` with the typed list, which breaks `.find`; this is the real shape. */
export interface ScreeningCasePage {
  items: ScreeningCase[];
  nextCursor: string | null;
}

export const screeningStatuses: ScreeningStatus[] = [
  'OPEN',
  'PENDING_APPROVAL',
  'CLEARED',
  'TRUE_MATCH',
];

/**
 * pty.Screening.caseGet: the case queue, newest first. Subject names are personal data: they stay in memory
 * (query cache) and never go into the route, the title or browser storage.
 * TODO(hardening): page through the cursor; the screen shows the first 200 cases.
 */
export function useScreeningCases(status: ScreeningStatus | '') {
  return useQuery({
    queryKey: ['pty', 'screening', 'cases', status],
    queryFn: ({ signal }) =>
      apiRequest<ScreeningCasePage>(`${base}/case-get`, {
        query: { status: status || undefined, limit: 200 },
        signal,
      }),
  });
}

/** pty.Screening.caseDecide (a command: Idempotency-Key): PROPOSE, then a second person APPROVEs or REJECTs. */
export function useDecideCase() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ body, key }: { body: ScreeningDecideRequest; key: string }) =>
      apiRequest<{ case: ScreeningCase }>(`${base}/case-decide`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSettled: () => client.invalidateQueries({ queryKey: ['pty', 'screening'] }),
  });
}
