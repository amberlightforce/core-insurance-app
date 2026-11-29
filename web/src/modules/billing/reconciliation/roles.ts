import { billingRoles } from '../../../auth/roles';

/** Billing staff import statements; the invariant report is also open to Finance and the platform admin. */
export const reconciliationRoles: readonly string[] = [
  ...billingRoles,
  'Staff.Finance',
  'Platform.Admin',
];
