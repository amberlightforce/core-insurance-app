import type { ApprovalListPage } from '../../../api/types';

export type Approval = NonNullable<ApprovalListPage['items']>[number];

/** The reason of a PFC.Release request reads «Release of MOTOR-GR 1.3.»; the subject id is the release, not the product. */
export function releaseSubject(a: Approval): { product: string; version: string } {
  const m = /^Release of (\S+) (\S+?)\.?$/.exec(a.request.reason ?? '');
  return { product: m?.[1] ?? '—', version: m?.[2] ?? '—' };
}

/** The change set a release approval is about travels in the request's diff (the sign-off call is keyed by it). */
export function releaseChangeSetId(a: Approval): string | null {
  const diff = a.request.diff as { changeSetId?: unknown } | undefined;
  return typeof diff?.changeSetId === 'string' ? diff.changeSetId : null;
}
