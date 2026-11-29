import type { StatusModelGetResponse } from './api';

/** The term states of the API contract (upper snake) and the names the status model uses (Pascal case). */
const modelState: Record<string, string> = {
  SCHEDULED: 'Scheduled',
  IN_FORCE: 'InForce',
  PENDING_CANCELLATION: 'PendingCancellation',
  CANCELLED: 'Cancelled',
  EXPIRED: 'Expired',
  VOIDED: 'Voided',
  REWRITTEN: 'Rewritten',
};

/** Whether the PolicyTerm table of pol.StatusModel.get has `trigger` from the term's state. */
export function termCanFire(
  model: StatusModelGetResponse | undefined,
  termState: string | undefined,
  trigger: string,
): boolean {
  const from = termState ? modelState[termState] : undefined;
  if (!model || !from) return false;
  const table = model.table?.find((x) => x.entity === 'PolicyTerm');
  return table?.transitions?.some((x) => x.from === from && x.trigger === trigger) ?? false;
}

/** Roles that may run the lifecycle commands (pol.Reinstatement / Suspension / Reactivation / Cancellation). */
export const lifecycleRoles: readonly string[] = ['Staff.Underwriter'];
/** pol.Renewal.nonRenew is a manager decision (the permission file gives it to the underwriting manager). */
export const nonRenewRoles: readonly string[] = ['Staff.UnderwritingManager'];

export const hasAnyRole = (roles: readonly string[], wanted: readonly string[]): boolean =>
  roles.some((r) => wanted.includes(r));

/**
 * Suspension is a transaction kind and a flag on the term, never a term state (D-CON-02): the term is suspended when its
 * latest suspension or reactivation transaction is a suspension.
 */
export function isSuspended(
  transactions: readonly { kind: string; sequence: number }[] | undefined,
): boolean {
  const last = [...(transactions ?? [])]
    .filter((x) => x.kind === 'SUSPENSION' || x.kind === 'REACTIVATION')
    .sort((a, b) => b.sequence - a.sequence)[0];
  return last?.kind === 'SUSPENSION';
}

/** The effective time of the term's latest cancellation transaction: the start of the reinstatement window. */
export function cancelledAtOf(
  transactions: readonly { kind: string; sequence: number; effectiveAt: string }[] | undefined,
): string | undefined {
  return [...(transactions ?? [])]
    .filter((x) => x.kind === 'CANCELLATION')
    .sort((a, b) => b.sequence - a.sequence)[0]?.effectiveAt;
}

export interface LifecycleOffers {
  reinstate: boolean;
  suspend: boolean;
  reactivate: boolean;
  rescind: boolean;
}

/**
 * Which lifecycle buttons the file offers. Reinstate and rescind follow the status model's term transitions; suspend and
 * reactivate are not term transitions, so they follow the flag derived from the transactions on a term that is in force
 * or still scheduled.
 */
export function lifecycleOffers(input: {
  permitted: boolean;
  model: StatusModelGetResponse | undefined;
  termState: string | undefined;
  suspended: boolean;
}): LifecycleOffers {
  const none = { reinstate: false, suspend: false, reactivate: false, rescind: false };
  if (!input.permitted) return none;
  const live = input.termState === 'IN_FORCE' || input.termState === 'SCHEDULED';
  return {
    reinstate: termCanFire(input.model, input.termState, 'Reinstate'),
    rescind:
      input.termState === 'PENDING_CANCELLATION' &&
      termCanFire(input.model, input.termState, 'Rescind'),
    suspend: live && !input.suspended,
    reactivate: live && input.suspended,
  };
}
