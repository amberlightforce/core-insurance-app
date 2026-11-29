import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type {
  ChangeSetCreateResponse,
  ChangeSetPatchOperation,
  ProductImportImportResponse,
  ProductVersionExportResponse,
} from '../../../api/types';

const pfc = '/api/pfc/v1';

export const changeSetKey = (id: string) => ['pfc', 'change-set', id] as const;

/** pfc.ChangeSet.get: the draft, its edit log and its lint findings (BO-PFC-11). */
export function useChangeSet(id: string | undefined) {
  return useQuery({
    queryKey: changeSetKey(String(id)),
    enabled: id !== undefined,
    queryFn: ({ signal }) =>
      apiRequest<ChangeSetCreateResponse>(`${pfc}/change-sets/${String(id)}`, { signal }),
  });
}

/** pfc.ProductVersion.export as JSON: the base version's definition, for the diff of the draft against it. */
export function useBaseSource(product: string | undefined, version: string | undefined) {
  return useQuery({
    queryKey: ['pfc', 'export', product, version],
    enabled: product !== undefined && version !== undefined,
    staleTime: Infinity,
    queryFn: ({ signal }) =>
      apiRequest<ProductVersionExportResponse>(`${pfc}/product-versions/export`, {
        query: { product, version, format: 'JSON' },
        signal,
      }),
  });
}

interface Keyed<Req> {
  request: Req;
  key: string;
  dryRun?: boolean;
}

function post<Req, Res>(path: string) {
  return ({ request, key, dryRun }: Keyed<Req>) =>
    apiRequest<Res>(`${pfc}/${path}`, {
      method: 'POST',
      body: request,
      idempotencyKey: key,
      ...(dryRun ? { query: { dryRun: true } } : {}),
    });
}

/** Every command answers with the new state: it replaces the cached change set so the editor never re-reads. */
function useStateMutation<Req extends { changeSetId?: string }>(path: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: post<Req, ChangeSetCreateResponse>(path),
    onSuccess: (res) => {
      client.setQueryData(changeSetKey(res.changeSetState.changeSetId), res);
    },
  });
}

export const useEditChangeSet = () =>
  useStateMutation<{
    changeSetId: string;
    recordVersion: number;
    edits: ChangeSetPatchOperation[];
  }>('change-sets/edit');
export const useRevertEdit = () =>
  useStateMutation<{ changeSetId: string; recordVersion: number; editId: string }>(
    'change-sets/revert',
  );
export const useRebaseChangeSet = () =>
  useStateMutation<{ changeSetId: string; recordVersion: number; targetVersion?: string }>(
    'change-sets/rebase',
  );
export const useAbandonChangeSet = () =>
  useStateMutation<{ changeSetId: string; recordVersion: number }>('change-sets/abandon');

/** pfc.ChangeSet.create: a new draft copied from a Locked version. */
export function useCreateChangeSet() {
  return useMutation({
    mutationFn: post<{ productCode: string; baseVersion: string }, ChangeSetCreateResponse>(
      'change-sets',
    ),
  });
}

/** pfc.ProductImport.import: a YAML or JSON source into a new draft; with `dryRun` only the lint report. */
export function useImportSource() {
  return useMutation({
    mutationFn: post<
      { source: string; format?: string; baseVersion?: string },
      ProductImportImportResponse
    >('product-imports/import'),
  });
}
