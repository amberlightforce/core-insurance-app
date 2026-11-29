import { useTranslation } from 'react-i18next';

import { StatusPill } from '../../../design-system';
import type { ApprovalStatus } from './api';
import { ageText } from './text';

const semantic = {
  PendingApproval: 'pending-approval',
  Approved: 'success',
  Rejected: 'error',
  Withdrawn: 'read-only',
} as const;

export function ApprovalStatusPill({ status }: { status: ApprovalStatus }) {
  const { t } = useTranslation('platform');
  return (
    <StatusPill
      semantic={semantic[status]}
      text={t(`approvals.status.${status}`)}
      announceChanges={false}
    />
  );
}

export function Age({ from }: { from: string }) {
  const { t } = useTranslation('platform');
  return <>{ageText(t, from)}</>;
}
