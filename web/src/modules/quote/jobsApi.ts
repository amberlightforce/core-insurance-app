import {
  keepPreviousData,
  useInfiniteQuery,
  useMutation,
  useQuery,
  useQueryClient,
} from '@tanstack/react-query';

import { apiRequest } from '../../api/client';
import type {
  JobCopyVersionRequest,
  JobCopyVersionResponse,
  JobGetResponse,
  JobListPage,
  JobNewVersionRequest,
  JobNewVersionResponse,
  JobNotTakenRequest,
  JobNotTakenResponse,
  JobRequoteRequest,
  JobRequoteResponse,
} from '../../api/types';
import { useIdempotencyKey } from '../../api/idempotency';

export interface QuoteListFilter {
  state?: string;
  producerCode?: string;
  productCode?: string;
}

const pageSize = 25;

/** pol.Job.list for new-business quotes (jobType SUBMISSION), newest first, keyset «load more». */
export function useQuoteList(filter: QuoteListFilter) {
  return useInfiniteQuery({
    queryKey: ['pol', 'jobs', 'list', filter],
    placeholderData: keepPreviousData,
    initialPageParam: null as string | null,
    getNextPageParam: (last: JobListPage) => last.nextCursor,
    queryFn: ({ pageParam, signal }) =>
      apiRequest<JobListPage>('/api/pol/v1/jobs', {
        query: {
          jobType: 'SUBMISSION',
          limit: pageSize,
          ...(filter.state ? { state: filter.state } : {}),
          ...(filter.producerCode ? { producerCode: filter.producerCode } : {}),
          ...(filter.productCode ? { productCode: filter.productCode } : {}),
          ...(pageParam ? { cursor: pageParam } : {}),
        },
        signal,
      }),
  });
}

/** pol.Job.get: the job with all its quote versions. */
export function useQuoteJob(jobId: string) {
  return useQuery({
    queryKey: ['pol', 'jobs', 'get', jobId],
    queryFn: ({ signal }) =>
      apiRequest<JobGetResponse>(`/api/pol/v1/jobs/${encodeURIComponent(jobId)}`, { signal }),
  });
}

/** The four lifecycle commands of a quote job; each refreshes the list and the job views. */
export function useQuoteCommands() {
  const client = useQueryClient();
  const { keyFor, release } = useIdempotencyKey();
  const done = async <T>(response: T) => {
    release();
    await client.invalidateQueries({ queryKey: ['pol', 'jobs'] });
    return response;
  };
  const post = <Res>(path: string, request: object) =>
    apiRequest<Res>(path, { method: 'POST', body: request, idempotencyKey: keyFor(request) }).then(
      done,
    );
  return {
    newVersion: useMutation({
      mutationFn: (r: JobNewVersionRequest) =>
        post<JobNewVersionResponse>('/api/pol/v1/jobs/new-version', r),
    }),
    requote: useMutation({
      mutationFn: (r: JobRequoteRequest) => post<JobRequoteResponse>('/api/pol/v1/jobs/requote', r),
    }),
    copyVersion: useMutation({
      mutationFn: (r: JobCopyVersionRequest) =>
        post<JobCopyVersionResponse>('/api/pol/v1/jobs/copy-version', r),
    }),
    notTaken: useMutation({
      mutationFn: (r: JobNotTakenRequest) =>
        post<JobNotTakenResponse>('/api/pol/v1/jobs/not-taken', r),
    }),
  };
}
