import { billingRoles } from '../../../auth/roles';
import { readSession } from '../../../dev-auth/devAuth';

function roles(): string[] {
  return readSession()?.user.roles ?? [];
}

/** Billing staff, finance and the platform admin read statements (server-enforced, bil.AccountCurrent.list). */
export const agencyViewRoles: readonly string[] = [
  ...billingRoles,
  'Staff.Finance',
  'Platform.Admin',
];

/** calculate, dispute and run-payments: Staff.Billing and Staff.BillingManager. */
export function canWorkAgency(): boolean {
  return roles().some((r) => r === 'Staff.Billing' || r === 'Staff.BillingManager');
}

/** Only a billing manager approves; the person who calculated lines is refused by the server. */
export function canApproveCommission(): boolean {
  return roles().includes('Staff.BillingManager');
}
