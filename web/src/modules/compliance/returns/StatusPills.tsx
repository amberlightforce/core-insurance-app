import { useTranslation } from 'react-i18next';

import { StatusPill } from '../../../design-system';

type Semantic = 'disabled' | 'pending-approval' | 'info' | 'success' | 'warning' | 'error';

const statusSemantic: Record<string, Semantic> = {
  DRAFT: 'info',
  READY: 'pending-approval',
  SUBMITTED: 'info',
  ACKNOWLEDGED: 'success',
  REJECTED: 'error',
  SUPERSEDED: 'disabled',
  IMPORTED: 'disabled',
  PROPOSED: 'info',
  DECIDED: 'pending-approval',
  TRANSMITTED: 'success',
};

const approvalSemantic: Record<string, Semantic> = {
  NONE: 'disabled',
  PENDING: 'pending-approval',
  APPROVED: 'success',
};

export function ReturnStatusPill({ status }: { status: string }) {
  const { t } = useTranslation('compliance');
  return (
    <StatusPill
      semantic={statusSemantic[status] ?? 'disabled'}
      text={t(`returns.status.${status}`, { defaultValue: status })}
    />
  );
}

export function ReturnApprovalPill({ status }: { status: string }) {
  const { t } = useTranslation('compliance');
  return (
    <StatusPill
      semantic={approvalSemantic[status] ?? 'disabled'}
      text={t(`returns.approval.${status}`, { defaultValue: status })}
    />
  );
}

export function ReturnOverduePill() {
  const { t } = useTranslation('compliance');
  return <StatusPill semantic="error" text={t('returns.overdue')} />;
}

export function LegalStatusPill({ status }: { status: string }) {
  const { t } = useTranslation('compliance');
  return (
    <StatusPill
      semantic={status === 'Settled' ? 'success' : 'warning'}
      text={t(`returns.legal.${status}`, { defaultValue: status })}
    />
  );
}

export function ProposalPill({ proposal }: { proposal: string }) {
  const { t } = useTranslation('compliance');
  return (
    <StatusPill
      semantic={proposal === 'CONFIRM' ? 'success' : proposal === 'DECLINE' ? 'error' : 'disabled'}
      text={t(`returns.enfia.proposal.${proposal}`, { defaultValue: proposal })}
    />
  );
}
