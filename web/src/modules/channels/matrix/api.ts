import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';

const base = '/api/chn/v1/permission-matrices';

/*
 * The generated chn.d.ts types every matrix field as `Unspecified`, so the real wire shapes (from
 * PermissionMatrixService in the Channels module) are written out here.
 */
export type MatrixStatus = 'DRAFT' | 'SUBMITTED' | 'SCHEDULED';
export type MatrixOutcome = 'ALLOW' | 'REFER' | 'DENY';
export type MatrixLevel = 'EU' | 'COUNTRY' | 'LE';

export interface MatrixVersion {
  matrixId: string;
  number: number;
  status: MatrixStatus;
  createdBy: string;
  createdAt: string;
  submittedBy?: string | null;
  approvedBy?: string | null;
  effectiveFrom?: string | null;
}

export interface MatrixEntry {
  transactionType: string;
  channel: string;
  actorType: string;
  productLine: string;
  outcome: MatrixOutcome;
  maxAmount?: string | null;
  level: MatrixLevel;
}

export interface ScenarioResult {
  name: string;
  expected: MatrixOutcome;
  actual: MatrixOutcome;
  pass: boolean;
  entryKey?: string | null;
  reasons: string[];
}

export interface MatrixChange {
  key: string;
  before: MatrixEntry;
  after: MatrixEntry;
}

export interface MatrixDiff {
  added: MatrixEntry[];
  removed: MatrixEntry[];
  changed: MatrixChange[];
}

/** get, create-draft and update-entry: the version with its entries. */
export interface MatrixDetail {
  version: { matrix: MatrixVersion; entries: MatrixEntry[] };
  results: ScenarioResult[];
  diff?: MatrixDiff | null;
}

/** submit, schedule and diff: the version only. */
export interface MatrixAnswer {
  version: MatrixVersion;
  results: ScenarioResult[];
  diff?: MatrixDiff | null;
}

export interface ScenarioRun {
  version?: MatrixVersion | null;
  results: ScenarioResult[];
}

/** A scenario as the engine reads it (REQ-CHN-049): what is asked and the outcome expected. */
export interface ScenarioInput {
  name: string;
  transactionType: string;
  channel: string;
  actorType: string;
  productLine?: string;
  amount?: string;
  expect: MatrixOutcome;
}

/** One entry change sent to create-draft / update-entry: an upsert, or `remove: true`. */
export interface EntryChange {
  transactionType: string;
  channel: string;
  actorType: string;
  productLine: string;
  outcome?: MatrixOutcome;
  maxAmount?: string | null;
  remove?: boolean;
}

const root = ['chn', 'matrix'] as const;

/** chn.PermissionMatrix.get: a matrix by id, or `active` for the one in force (404 when none is). */
export function useMatrix(id: string) {
  return useQuery({
    queryKey: [...root, id],
    queryFn: ({ signal }) =>
      apiRequest<MatrixDetail>(`${base}/${encodeURIComponent(id)}`, { signal }),
    retry: false,
  });
}

/** chn.PermissionMatrix.diff: a matrix against another (default: the one in force). */
export function useMatrixDiff(id: string | undefined, against?: string) {
  return useQuery({
    queryKey: [...root, 'diff', id, against ?? 'active'],
    enabled: id !== undefined,
    queryFn: ({ signal }) =>
      apiRequest<MatrixAnswer>(`${base}/diff`, {
        query: { id, ...(against ? { against } : {}) },
        signal,
      }),
    retry: false,
  });
}

interface CommandVars<B> {
  body: B;
  key: string;
}

/** Every matrix command sends an Idempotency-Key, including run-scenarios (a query the server does not replay). */
function useCommand<B, R>(
  path: string,
  onDone?: (result: R, client: ReturnType<typeof useQueryClient>) => void,
) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ body, key }: CommandVars<B>) =>
      apiRequest<R>(`${base}/${path}`, { method: 'POST', body, idempotencyKey: key }),
    onSuccess: (result) => {
      onDone?.(result, client);
      return client.invalidateQueries({ queryKey: root });
    },
  });
}

export interface DraftBody {
  version?: number;
  entries?: EntryChange[];
  scenarios?: ScenarioInput[];
}

/** chn.PermissionMatrix.createDraft: a new draft copied from the matrix in force (or the named version). */
export const useCreateDraft = () => useCommand<DraftBody, MatrixDetail>('create-draft');

export interface UpdateBody {
  matrixId: string;
  entries?: EntryChange[];
  scenarios?: ScenarioInput[];
}

/** chn.PermissionMatrix.updateEntry: upsert or remove entries of a DRAFT, and optionally replace its scenarios. */
export const useUpdateEntry = () => useCommand<UpdateBody, MatrixDetail>('update-entry');

/** chn.PermissionMatrix.runScenarios: runs scenarios against a matrix; writes nothing. */
export function useRunScenarios() {
  return useMutation({
    mutationFn: ({ body, key }: CommandVars<UpdateBody>) =>
      apiRequest<ScenarioRun>(`${base}/run-scenarios`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
  });
}

/** chn.PermissionMatrix.submit: the maker sends a DRAFT for approval (every scenario must pass). */
export const useSubmitMatrix = () => useCommand<{ matrixId: string }, MatrixAnswer>('submit');

/** chn.PermissionMatrix.schedule: a different checker activates a SUBMITTED matrix from `effectiveFrom`. */
export const useScheduleMatrix = () =>
  useCommand<{ matrixId: string; effectiveFrom?: string }, MatrixAnswer>('schedule');
