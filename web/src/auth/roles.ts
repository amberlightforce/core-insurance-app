/**
 * The one role model of the staff web app: every route guard (`RequireRole`) and every rail entry
 * (`app-shell/navigation.ts`) takes its role list from here, so a screen is never shown in the nav to a user the route
 * refuses (or the other way round). The API still enforces permissions on every call.
 */

/** Roles that work claims (dev users `claims` and `claimsmgr`). */
export const claimsRoles = ['Staff.ClaimsHandler', 'Staff.ClaimsManager'] as const;

/** Roles that work underwriting referrals (permission uw.Referral.list; dev users `uwsenior`, `superuser`). */
export const underwritingRoles = ['Staff.UnderwritingManager', 'Platform.Admin'] as const;

/**
 * Roles that author and release underwriting rule sets and the issue-type catalogue (permissions uw.RuleSet.*,
 * uw.IssueType.upsert). A sub-role of the underwriting roles: the managers, who are also the release checkers.
 */
export const ruleSetAuthorRoles = underwritingRoles;

/** Roles that run and watch the batch renewal run (permissions pol.RenewalRun.*; the underwriting managers only). */
export const renewalRoles = ['Staff.UnderwritingManager'] as const;

/** Roles that review pack-rollback exceptions (the same reviewers as the referral workbench). */
export const packRollbackReviewerRoles = underwritingRoles;

/**
 * Roles that see the WRK task inbox (permissions wrk.Activity.list / get, queue visibility of the PSR and
 * pack-rollback queues; Work's WorkCatalog). The API still filters every list to the queues the caller may see.
 */
export const workInboxRoles = [
  'Staff.UnderwritingManager',
  'Staff.Underwriter',
  'Platform.Admin',
] as const;

/** Roles that work the inbound document intake (wrk.InboundDocument.* in Work's permission grants). */
export const inboundRoles = [
  'Staff.Underwriter',
  'Staff.UnderwritingManager',
  'Staff.Billing',
  'Staff.BillingManager',
  'Staff.ClaimsHandler',
  'Staff.ClaimsManager',
  'Platform.Admin',
] as const;

/** Managers of those areas: relink, redact and export of inbound documents. */
export const inboundManagerRoles = [
  'Staff.UnderwritingManager',
  'Staff.BillingManager',
  'Staff.ClaimsManager',
  'Platform.Admin',
] as const;

/** Roles that work distance-withdrawal requests (permission chn.Withdrawal.list). */
export const withdrawalRoles = ['Staff.Underwriter', 'Staff.Billing', 'Platform.Admin'] as const;

/**
 * Roles that read the transaction-permission matrix, run its scenarios and compare versions
 * (chn.PermissionMatrix.get / diff / runScenarios; dev users `underwriter`, `uwmanager`).
 */
export const permissionMatrixRoles = [
  'Staff.Underwriter',
  'Staff.UnderwritingManager',
  'Platform.Admin',
] as const;
/** Makers: create a draft, edit its entries and submit it (chn.PermissionMatrix.createDraft / updateEntry / submit). */
export const permissionMatrixMakerRoles = ['Staff.Underwriter', 'Platform.Admin'] as const;
/** Checkers: approve and schedule a submitted matrix (chn.PermissionMatrix.schedule). */
export const permissionMatrixCheckerRoles = [
  'Staff.UnderwritingManager',
  'Platform.Admin',
] as const;

/** Roles that see the billing back-office screens: refunds, receivables, releases, delinquency. */
export const billingRoles = ['Staff.Billing', 'Staff.BillingManager'] as const;

/** Roles that work intermediaries and producer codes (permissions pty.Intermediary.*, pty.ProducerCode.*; dev user `underwriter`). */
export const intermediaryRoles = ['Staff.Underwriter', 'Platform.Admin'] as const;

/** Roles that see the configuration change requests (permission mkt.ConfigChangeRequest.list). */
export const configRoles = [
  'Platform.ReleaseManager',
  'Platform.DesignAuthority',
  'Platform.Admin',
] as const;

/** Roles that manage pack activation (illustrative; permission mkt.Pack.list). */
export const packRoles = [
  'Platform.ReleaseManager',
  'Platform.DesignAuthority',
  'Platform.Admin',
] as const;

/** Roles that work data migration (permissions mig.Batch.*, mig.Routing.*; dev role Staff.MigrationManager). */
export const migrationRoles = ['Staff.MigrationManager', 'Platform.Admin'] as const;

/** Roles that work the DSAR console (permissions cmp.Dsar.*, cmp.DisclosureLog.*). */
export const dsarRoles = ['Staff.ComplianceOfficer', 'Platform.Admin'] as const;

/** Roles that work the compliance landing: complaints and statutory clocks (cmp.Complaint.*, cmp.Clock.*). */
export const complianceRoles = ['Staff.ComplianceOfficer', 'Platform.Admin'] as const;

/** Roles that administer the AI control plane (illustrative; plt.AiToggle.set / plt.Ai.killSwitch). */
export const aiAdminRoles = ['Platform.Admin', 'Platform.AiGovernor'] as const;

/** Everyone who works the reinsurance screens (D-SL4-16); `Platform.Admin` for the superuser. */
export const reinsuranceRoles = [
  'Staff.ReinsuranceAccountant',
  'Staff.ReinsuranceManager',
  'Staff.RecoverySpecialist',
  'Platform.Admin',
] as const;

export function hasAnyRole(userRoles: readonly string[], allowed: readonly string[]): boolean {
  return userRoles.some((role) => allowed.includes(role));
}

/** Fiscal documents and reconciliation breaks (cmp.FiscalDocument.get/listBySource, cmp.FiscalReconciliation.breaks). */
export const fiscalRoles = ['Staff.ComplianceOfficer', 'Staff.Billing', 'Platform.Admin'] as const;
/** Roles that browse the product catalogue (permission pfc.Product.list). */
export const productRoles = [
  'Staff.Underwriter',
  'Staff.Billing',
  'Platform.Admin',
  'Platform.ReleaseManager',
  'Platform.DesignAuthority',
] as const;

/** Roles that work the finance operations screens: trial balance, manual journals, intake exceptions, period close, earning (fin.* grants). */
export const financeRoles = ['Staff.Finance', 'Platform.Admin'] as const;

/** The customer portal role (BO-CHN-01; dev user `customer`). Portal screens live under `/portal/*` (BO-CHN-12). */
export const portalRoles = ['Customer.Portal'] as const;

/** Anyone who holds a role other than the portal role works in the staff app. */
export function hasStaffAccess(userRoles: readonly string[]): boolean {
  return userRoles.some((role) => !(portalRoles as readonly string[]).includes(role));
}

/** A customer who is only a customer: sent to the portal, refused by the staff shell. */
export function isPortalCustomerOnly(userRoles: readonly string[]): boolean {
  return hasAnyRole(userRoles, portalRoles) && !hasStaffAccess(userRoles);
}

/** Where a freshly signed-in user lands: the portal for a customer, the staff home for everyone else. */
export function landingPathFor(userRoles: readonly string[]): string {
  return isPortalCustomerOnly(userRoles) ? '/portal' : '/';
}

/** Roles that read the audit trail, verify its chain and export it (permissions plt.Audit.query / verify / export). */
export const auditRoles = ['Platform.Admin', 'Staff.ComplianceOfficer'] as const;

/** Roles that work the maker-checker inbox (permissions plt.Approval.list / get / decide / withdraw in Platform:Permissions). */
export const approvalRoles = [
  'Staff.ClaimsHandler',
  'Staff.ClaimsManager',
  'Platform.Admin',
] as const;

/** Roles that read migration data quality and mapping (mig.Dq.findings, mig.Mapping.*): the data steward joins. */
export const migrationDataRoles = [
  'Staff.MigrationManager',
  'Staff.DataSteward',
  'Platform.Admin',
] as const;

/** Roles that read renewal-conversion waves (mig.Wave.get); only the migration manager changes them. */
export const migrationWaveRoles = [
  'Staff.MigrationManager',
  'Staff.DataSteward',
  'Staff.Finance',
  'Staff.ComplianceOfficer',
  'Platform.Admin',
] as const;

/**
 * Roles that read reconciliation, sign-off and cut-over plans (mig.Recon.results, mig.Signoff.status, mig.Cutover.get) and
 * that may waive a variance or sign (mig.Signoff.waive/approve/reject): the three signatories' roles.
 */
export const migrationSignoffRoles = [
  'Staff.MigrationManager',
  'Staff.Finance',
  'Staff.ComplianceOfficer',
  'Platform.Admin',
] as const;

/** Roles that waive a data quality finding (mig.Dq.waive). */
export const dataStewardRoles = ['Staff.DataSteward', 'Platform.Admin'] as const;

/** Roles that read and write notes on a business object (permissions wrk.Note.create/list/get/search/edit/history/delete). */
export const noteRoles = [
  'Staff.Underwriter',
  'Staff.UnderwritingManager',
  'Staff.Billing',
  'Staff.BillingManager',
  'Staff.ClaimsHandler',
  'Staff.ClaimsManager',
  'Platform.Admin',
] as const;

/** Roles that export an object's notes as CSV (permission wrk.Note.export): the managers. */
export const noteExportRoles = [
  'Staff.UnderwritingManager',
  'Staff.BillingManager',
  'Staff.ClaimsManager',
  'Platform.Admin',
] as const;

/** Roles that browse rating artefacts and worksheets (permissions rat.RatingArtifact.list/get, rat.Worksheet.*). */
export const ratingRoles = [
  'Staff.Underwriter',
  'Staff.UnderwritingManager',
  'Staff.Billing',
  'Platform.ReleaseManager',
  'Platform.DesignAuthority',
  'Platform.Admin',
] as const;

/** Makers of a rating release: rate-table import, build, submit, golden suites (rat.RatingArtifact.build/submit, rat.RateTable.import). */
export const ratingMakerRoles = [
  'Staff.UnderwritingManager',
  'Platform.ReleaseManager',
  'Platform.Admin',
] as const;

/** Checkers of a rating release: return, schedule (rat.RatingArtifact.return/schedule). */
export const ratingCheckerRoles = ['Platform.DesignAuthority', 'Platform.Admin'] as const;

/** Who may cancel a schedule or roll back an activation (rat.RatingArtifact.cancelSchedule/rollback). */
export const ratingRollbackRoles = [
  'Platform.DesignAuthority',
  'Platform.ReleaseManager',
  'Platform.Admin',
] as const;

/** Roles that work back-office requests (permissions wrk.Request.* in Work's grants). */
export const requestRoles = [
  'Staff.Underwriter',
  'Staff.UnderwritingManager',
  'Staff.Billing',
  'Staff.BillingManager',
  'Staff.ClaimsHandler',
  'Staff.ClaimsManager',
  'Staff.ComplianceOfficer',
  'Platform.Admin',
] as const;

/** Managers who may convert a request to a complaint (wrk.Request.toComplaint). */
export const requestManagerRoles = [
  'Staff.UnderwritingManager',
  'Staff.BillingManager',
  'Staff.ClaimsManager',
  'Staff.ComplianceOfficer',
  'Platform.Admin',
] as const;
