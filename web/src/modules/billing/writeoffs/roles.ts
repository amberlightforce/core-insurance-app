import { billingRoles } from '../../../auth/roles';
import { readSession } from '../../../dev-auth/devAuth';

/** Billing staff and the platform admin read the inbox; clerks propose and post, the manager decides. */
export const writeOffViewRoles: readonly string[] = [...billingRoles, 'Platform.Admin'];
const decideRole = 'Staff.BillingManager';

function session() {
  return readSession();
}

export function canProposeWriteOff(): boolean {
  const roles = session()?.user.roles ?? [];
  return billingRoles.some((r) => roles.includes(r));
}

/**
 * Whether to offer approve/reject. The proposer never decides their own write-off; this only hides the control,
 * the server enforces separation of duties and BIL.WRITE_OFF authority on every decision.
 */
export function canOfferWriteOffDecision(proposedBy: string): boolean {
  const s = session();
  return !!s && s.user.roles.includes(decideRole) && s.user.id !== proposedBy;
}

export function isOwnWriteOff(proposedBy: string): boolean {
  return session()?.user.id === proposedBy;
}
