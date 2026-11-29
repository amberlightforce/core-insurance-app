import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type {
  ReturnEnvelope,
  ReturnKind,
  ReturnOperation,
  ReturnPage,
  ReturnStatus,
} from './types';

const segment: Record<ReturnKind, string> = { tax: 'tax-returns', levy: 'levy-returns' };
const base = (kind: ReturnKind) => `/api/fin/v1/${segment[kind]}`;

/** fin.TaxReturn.list / fin.LevyReturn.list. */
export function useReturns(
  kind: ReturnKind,
  filters: { period: string; status: ReturnStatus | '' },
) {
  return useQuery({
    queryKey: ['fin', 'returns', kind, filters],
    queryFn: ({ signal }) =>
      apiRequest<ReturnPage>(base(kind), {
        query: {
          period: filters.period || undefined,
          status: filters.status || undefined,
          limit: 100,
        },
        signal,
      }),
  });
}

/** fin.TaxReturn.get / fin.LevyReturn.get. */
export function useReturn(kind: ReturnKind, id: string) {
  return useQuery({
    queryKey: ['fin', 'return', kind, id],
    queryFn: ({ signal }) =>
      apiRequest<ReturnEnvelope>(`${base(kind)}/${encodeURIComponent(id)}`, { signal }),
  });
}

/**
 * One command of the return (recalculate, add-adjustment, generate-file, transition, record-filing, request-payment).
 * The server is the authority: four-eyes (maker is not checker), the frozen content hash, filing locks and the legal
 * status gate answer as problems that the calling dialog shows in place.
 */
export function useReturnCommand(kind: ReturnKind, operation: ReturnOperation) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ body, key }: { body: Record<string, unknown>; key: string }) =>
      apiRequest<ReturnEnvelope>(`${base(kind)}/${operation}`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: ['fin', 'returns'] });
      void client.invalidateQueries({ queryKey: ['fin', 'return'] });
    },
  });
}
