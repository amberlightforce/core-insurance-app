import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Mig } from '../../../api/generated/mig';

/**
 * Staged snapshots, data quality profile and findings, and mapping specs (BO-MIG-03/04). The server runs the rules,
 * decides who may waive and enforces maker ≠ checker on a spec; the browser sends ids and reasons.
 */
type Schemas = Mig['schemas'];

export type StagingSnapshot = Schemas['StagingSnapshot'];
export type DqRun = Schemas['DqRun'];
export type DqFinding = Schemas['DqFinding'];
export type DqFindingList = Schemas['DqFindingList'];
export type DqWaiver = Schemas['DqWaiver'];
export type DqObjectProfile = Schemas['DqObjectProfile'];
export type MappingSpec = Schemas['MappingSpec'];
export type MappingPreview = Schemas['MappingPreview'];
export type MappingPreviewItem = Schemas['MappingPreviewItem'];
export type MappingFieldSpec = Schemas['MappingFieldSpec'];
export type SpecStatus = MappingSpec['status'];

const root = '/api/mig/v1';

export function useSnapshots() {
  return useQuery({
    queryKey: ['mig', 'snapshots'],
    queryFn: ({ signal }) =>
      apiRequest<Schemas['StagingSnapshotList']>(`${root}/staging/snapshots`, { signal }),
  });
}

export interface FindingFilter {
  severity: string;
  ruleCode: string;
  objectType: string;
  includeWaived: boolean;
}

export function useFindings(snapshotId: string | null, filter: FindingFilter) {
  return useQuery({
    queryKey: ['mig', 'findings', snapshotId, filter],
    enabled: snapshotId !== null,
    retry: false,
    queryFn: ({ signal }) =>
      apiRequest<DqFindingList>(`${root}/quality/findings`, {
        signal,
        query: {
          snapshotId: snapshotId ?? '',
          limit: 200,
          includeWaived: filter.includeWaived,
          ...(filter.severity ? { severity: filter.severity } : {}),
          ...(filter.ruleCode ? { ruleCode: filter.ruleCode } : {}),
          ...(filter.objectType ? { objectType: filter.objectType } : {}),
        },
      }),
  });
}

/** mig.Profile.run: profile the snapshot and run the rule set; the findings view then shows the new run. */
export function useRunProfile() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ snapshotId, key }: { snapshotId: string; key: string }) =>
      apiRequest<DqRun>(`${root}/quality/profile/run`, {
        method: 'POST',
        body: { snapshotId },
        idempotencyKey: key,
      }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['mig', 'findings'] }),
  });
}

export function useWaive() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({
      body,
      key,
    }: {
      body: { findingId: string; reason: string; expiresOn: string };
      key: string;
    }) =>
      apiRequest<DqWaiver>(`${root}/quality/waive`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['mig', 'findings'] }),
  });
}

export function useSpecs() {
  return useQuery({
    queryKey: ['mig', 'specs'],
    queryFn: ({ signal }) =>
      apiRequest<Schemas['MappingSpecList']>(`${root}/mapping/specs`, { signal }),
  });
}

/** mig.Mapping.publish: the maker puts a DRAFT forward, a different person approves or rejects. */
export function usePublishSpec() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({
      body,
      key,
    }: {
      body: { specId: string; reject?: boolean; comment?: string };
      key: string;
    }) =>
      apiRequest<MappingSpec>(`${root}/mapping/publish`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['mig', 'specs'] }),
  });
}

/** mig.Mapping.preview: a POST, so it carries a key (a retry is a fresh read). Nothing is written; the sample shows mapped items, issues and unmapped codes. */
export function usePreview() {
  return useMutation({
    mutationFn: (body: {
      specId: string;
      snapshotId: string;
      sampleSize: number;
      requireCleanDq: boolean;
    }) =>
      apiRequest<MappingPreview>(`${root}/mapping/preview`, {
        method: 'POST',
        body,
        idempotencyKey: crypto.randomUUID(),
      }),
  });
}
