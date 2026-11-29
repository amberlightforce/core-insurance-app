import type { SemanticStatus } from '../../design-system';

/** Status pill semantics of the intermediary lifecycle, producer code and CPD status (labels come from i18n). */
export const statusSemantic: Record<string, SemanticStatus> = {
  ONBOARDING: 'info',
  ACTIVE: 'success',
  SUSPENDED: 'warning',
  TERMINATED: 'read-only',
  COMPLIANT: 'success',
  AT_RISK: 'warning',
  NON_COMPLIANT: 'error',
};

/** Intermediary categories offered on create (codes of the Greek pack's category list, REQ-PTY-187). */
export const intermediaryTypes = ['INSURANCE_AGENT', 'INSURANCE_BROKER', 'TIED_AGENT'] as const;
