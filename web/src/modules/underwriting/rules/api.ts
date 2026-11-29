import { useQuery } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Uw } from '../../../api/generated/uw';

/**
 * Rule-set authoring and release reads and writes (BO-UW-15). Every rule is checked by the server (compile, test
 * cover, translations, maker-checker); nothing here decides whether a release is allowed (PITFALLS 1-7), so a
 * refusal comes back as a problem and is shown in place.
 */
type Schemas = Uw['schemas'];

export type RuleSetVersionSummary = Schemas['RuleSetVersionSummary'];
export type RuleSetVersionDetail = Schemas['RuleSetVersionDetail'];
export type RuleSetStatus = RuleSetVersionDetail['status'];
export type RuleSetDefinition = Schemas['RuleSetDefinition'];
export type RuleSetRule = Schemas['RuleSetRule'];
export type RuleSetTestCase = Schemas['RuleSetTestCase'];
export type RuleSetEditPatch = Schemas['RuleSetEditPatch'];
export type RuleSetAuthoringResponse = Schemas['RuleSetAuthoringResponse'];
export type RuleSetValidationReport = Schemas['RuleSetValidationReport'];
export type RuleSetSimulateResponse = Schemas['RuleSetSimulateResponse'];
export type RuleSetReleaseResponse = Schemas['RuleSetReleaseResponse'];
export type IssueTypeItem = Schemas['IssueTypeItem'];
export type IssueTypeUpsertRequest = Schemas['IssueTypeUpsertRequest'];

export const ruleSetStatuses = [
  'Draft',
  'Submitted',
  'Approved',
  'Active',
  'Superseded',
  'Retired',
] as const satisfies readonly RuleSetStatus[];

const root = '/api/uw/v1/rule-sets';
const issueTypesRoot = '/api/uw/v1/issue-types';

export const ruleSetKeys = {
  all: ['uw', 'rule-sets'] as const,
  list: (q: string, status: string) => ['uw', 'rule-sets', 'list', q, status] as const,
  one: (code: string, version: string) => ['uw', 'rule-sets', 'get', code, version] as const,
  issueTypes: ['uw', 'issue-types'] as const,
};

/** uw.RuleSet.search: every stored version, followed to the last page (the catalogue is small). */
export function useRuleSetList(q: string, status: string) {
  return useQuery({
    queryKey: ruleSetKeys.list(q, status),
    queryFn: async ({ signal }) => {
      const items: RuleSetVersionSummary[] = [];
      let cursor: string | null = null;
      do {
        const page: { items: RuleSetVersionSummary[]; nextCursor: string | null } =
          await apiRequest(root, {
            query: {
              limit: 100,
              ...(q ? { q } : {}),
              ...(status ? { status } : {}),
              ...(cursor ? { cursor } : {}),
            },
            signal,
          });
        items.push(...page.items);
        cursor = page.nextCursor;
      } while (cursor);
      return items;
    },
  });
}

/** uw.RuleSet.get: one version with its definition and a fresh validation report. */
export function useRuleSet(code: string, version: string) {
  return useQuery({
    queryKey: ruleSetKeys.one(code, version),
    queryFn: ({ signal }) =>
      apiRequest<RuleSetAuthoringResponse>(
        `${root}/${encodeURIComponent(code)}/versions/${encodeURIComponent(version)}`,
        { signal },
      ),
  });
}

/** uw.IssueType.search: the catalogue by code. */
export function useIssueTypes(q: string, activeOnly: boolean) {
  return useQuery({
    queryKey: [...ruleSetKeys.issueTypes, q, activeOnly],
    queryFn: async ({ signal }) => {
      const items: IssueTypeItem[] = [];
      let cursor: string | null = null;
      do {
        const page: { items: IssueTypeItem[]; nextCursor: string | null } = await apiRequest(
          `${issueTypesRoot}/search`,
          {
            query: {
              limit: 100,
              ...(q ? { q } : {}),
              ...(activeOnly ? { activeOnly: true } : {}),
              ...(cursor ? { cursor } : {}),
            },
            signal,
          },
        );
        items.push(...page.items);
        cursor = page.nextCursor;
      } while (cursor);
      return items;
    },
  });
}

export function createRuleSet(
  body: { ruleSetCode: string; productCode: string; checkpoint: string; note?: string },
  key: string,
) {
  return apiRequest<RuleSetAuthoringResponse>(root, {
    method: 'POST',
    body,
    idempotencyKey: key,
  });
}

export function draftRuleSet(body: { ruleSetCode: string; fromVersion: string }, key: string) {
  return apiRequest<RuleSetAuthoringResponse>(`${root}/draft`, {
    method: 'POST',
    body,
    idempotencyKey: key,
  });
}

export function editRuleSet(
  body: {
    ruleSetCode: string;
    version: string;
    recordVersion: number;
    patches: RuleSetEditPatch[];
  },
  key: string,
) {
  return apiRequest<RuleSetAuthoringResponse>(`${root}/edit`, {
    method: 'POST',
    body,
    idempotencyKey: key,
  });
}

/** validate and test are read-only POSTs (a body only), so they carry no Idempotency-Key. */
export function runCheck(kind: 'validate' | 'test', code: string, version: string) {
  return apiRequest<RuleSetValidationReport>(`${root}/${kind}`, {
    method: 'POST',
    body: { ruleSetCode: code, version },
  });
}

export function simulateRuleSet(code: string, version: string, limit: number) {
  return apiRequest<RuleSetSimulateResponse>(`${root}/simulate`, {
    method: 'POST',
    body: { ruleSetCode: code, version, limit },
  });
}

export function exportRuleSet(code: string, version: string) {
  return apiRequest<{ document: unknown }>(`${root}/export`, {
    method: 'POST',
    body: { ruleSetCode: code, version },
  });
}

export function submitRuleSet(
  body: { ruleSetCode: string; version: string; reason: string },
  key: string,
) {
  return apiRequest<RuleSetReleaseResponse>(`${root}/submit`, {
    method: 'POST',
    body,
    idempotencyKey: key,
  });
}

export function approveRuleSet(
  body: { ruleSetCode: string; version: string; decision: 'Approve' | 'Reject'; reason: string },
  key: string,
) {
  return apiRequest<RuleSetReleaseResponse>(`${root}/approve`, {
    method: 'POST',
    body,
    idempotencyKey: key,
  });
}

export function scheduleRuleSet(
  body: { ruleSetCode: string; version: string; effectiveFrom: string },
  key: string,
) {
  return apiRequest<RuleSetReleaseResponse>(`${root}/schedule`, {
    method: 'POST',
    body,
    idempotencyKey: key,
  });
}

export function upsertIssueType(body: IssueTypeUpsertRequest, key: string) {
  return apiRequest<IssueTypeItem>(`${issueTypesRoot}/upsert`, {
    method: 'POST',
    body,
    idempotencyKey: key,
  });
}
