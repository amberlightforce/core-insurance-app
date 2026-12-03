import { useTranslation } from 'react-i18next';

import { StatusPill, type SemanticStatus } from '../../../design-system';
import type { RenewalItemOutcome, RenewalRunStatus } from './api';

const runSemantic: Record<RenewalRunStatus, SemanticStatus> = {
  RUNNING: 'info',
  PAUSED: 'warning',
  COMPLETED: 'success',
  COMPLETED_WITH_ERRORS: 'error',
};

const outcomeSemantic: Record<RenewalItemOutcome, SemanticStatus> = {
  PENDING: 'disabled',
  CREATED: 'success',
  WOULD_CREATE: 'info',
  SKIPPED_NON_RENEWED: 'read-only',
  SKIPPED_VULNERABLE: 'warning',
  SKIPPED_EXISTING: 'read-only',
  FAILED: 'error',
};

export function RunStatusPill({ status }: { status: RenewalRunStatus }) {
  const { t } = useTranslation('policy');
  return (
    <StatusPill
      semantic={runSemantic[status]}
      text={t(`renewals.status.${status}`)}
      isPending={status === 'RUNNING'}
      announceChanges={false}
    />
  );
}

export function OutcomePill({ outcome }: { outcome: RenewalItemOutcome }) {
  const { t } = useTranslation('policy');
  return (
    <StatusPill
      semantic={outcomeSemantic[outcome]}
      text={t(`renewals.outcome.${outcome}`)}
      announceChanges={false}
    />
  );
}
