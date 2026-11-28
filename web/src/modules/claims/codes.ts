/**
 * Code lists of the claims screens. All are ILLUSTRATIVE (PRD-07 §16.5 open): the loss-cause list is a free code
 * list until the reference data work package, the same for duplicate reasons. Labels live in the `claims`
 * namespace under `codes.<list>.<CODE>`.
 */
export const lossCauses = [
  'COLLISION',
  'THEFT',
  'FIRE',
  'GLASS',
  'GLASS_BREAKAGE',
  'VANDALISM',
  'WEATHER',
] as const;

/** Receipt media of SCR-CLM-01 (a contract list, REQ-CLM-036). */
export const receiptMedia = [
  'TELEPHONE',
  'EMAIL',
  'LETTER',
  'FAX',
  'SMS',
  'IN_PERSON',
  'ELECTRONIC',
] as const;

/** Reason codes for the duplicate decision (illustrative). */
export const duplicateReasons = [
  'SAME_LOSS',
  'DIFFERENT_LOSS',
  'ADDITIONAL_PARTY_SAME_LOSS',
  'CUSTOMER_CONFIRMED',
] as const;

/** Reason codes for a second open exposure on the same coverage and claimant (illustrative, REQ-CLM-063). */
export const exposureDuplicateReasons = ['ADDITIONAL_DAMAGE', 'SEPARATE_INCIDENT'] as const;

/** Cost types and categories of the motor slice (illustrative, D-SL2-04). */
export const costTypes = ['INDEMNITY', 'EXPENSE_ALLOCATED'] as const;
export const costCategories: Record<string, readonly string[]> = {
  INDEMNITY: ['VEHICLE_REPAIR', 'TOTAL_LOSS'],
  EXPENSE_ALLOCATED: ['ASSESSOR_FEE'],
};

/** Reason codes for a manual reserve change (illustrative; a reason is mandatory, REQ-CLM-098). */
export const reserveReasons = [
  'INITIAL_ESTIMATE',
  'REVISED_ESTIMATE',
  'ASSESSOR_REPORT',
  'ADDITIONAL_DAMAGE',
] as const;

/** Closure outcomes a handler can choose (Denied needs a coverage decision, a later work package). */
export const closeOutcomes = ['COMPLETED', 'WITHDRAWN', 'DUPLICATE', 'NO_PAYMENT'] as const;

/** Reasons the close guard reports per exposure (REQ-CLM-072). */
export const closeGuardReasons = ['OPEN_RESERVE', 'PAYMENT_PENDING'] as const;

/** CLM sends «VO_P_MATCHED», BIL «VoPMatched»: both normalise to «vopmatched», the key of the label. */
export function verificationKey(status: string): string {
  return status.replaceAll('_', '').toLowerCase();
}

/** Reason codes of reopening a claim or an exposure, and of merging a duplicate (illustrative, REQ-CLM-042/071). */
export const reopenReasons = [
  'NEW_INFORMATION',
  'CLOSED_IN_ERROR',
  'ADDITIONAL_DAMAGE',
  'APPEAL',
] as const;
export const mergeReasons = ['SAME_LOSS', 'DUPLICATE_NOTIFICATION'] as const;

/** Coverage decision outcomes and their illustrative reason codes (BO-CLM-03). */
export const coverageOutcomes = ['COVERED', 'DENIED', 'RESERVATION_OF_RIGHTS'] as const;
export const coverageReasons: Record<(typeof coverageOutcomes)[number], readonly string[]> = {
  COVERED: ['POLICY_IN_FORCE', 'COVERAGE_CONFIRMED'],
  DENIED: ['EXCLUSION_APPLIES', 'POLICY_NOT_IN_FORCE', 'LATE_NOTICE', 'NON_DISCLOSURE'],
  RESERVATION_OF_RIGHTS: ['INVESTIGATION_PENDING', 'COVERAGE_DOUBT'],
};

/** Exposure close outcomes (the contract list). */
export const exposureCloseOutcomes = closeOutcomes;
