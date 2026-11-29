import { useTranslation } from 'react-i18next';

import { Banner, StatusPill, type SemanticStatus } from '../../../design-system';
import { isSettled, type Reconciliation, type ReturnStage } from './types';

const stageSemantic: Record<ReturnStage, SemanticStatus> = {
  DRAFT: 'info',
  SUBMITTED: 'pending-approval',
  REVIEWED: 'success',
  FILED: 'locked',
  PAID: 'success',
};

const reconSemantic: Record<Reconciliation, SemanticStatus> = {
  MATCHED: 'success',
  EXPLAINED: 'info',
  UNEXPLAINED: 'error',
};

/** Stage of a return: draft, submitted (waits for a second user), reviewed, filed (locked) or paid. */
export function ReturnStagePill({ stage }: { stage: ReturnStage }) {
  const { t } = useTranslation('finance');
  return (
    <StatusPill
      semantic={stageSemantic[stage]}
      text={t(`returns.stage.${stage}`)}
      announceChanges={false}
    />
  );
}

/** Whether the ledger and the BIL tax lines agree, differ with an explaining adjustment, or differ unexplained. */
export function ReconciliationPill({ value }: { value: Reconciliation }) {
  const { t } = useTranslation('finance');
  return (
    <StatusPill
      semantic={reconSemantic[value]}
      text={t(`returns.recon.${value}`)}
      announceChanges={false}
    />
  );
}

/** The legal status of the rules the figures rest on; anything but Settled is flagged and Production refuses it. */
export function LegalStatusPill({ legalStatus }: { legalStatus: string }) {
  const { t } = useTranslation('finance');
  return (
    <StatusPill
      semantic={isSettled(legalStatus) ? 'success' : 'warning'}
      text={t('returns.legal.pill', { status: legalStatus })}
      announceChanges={false}
    />
  );
}

/** Unverified and PendingOpinion rules are shown plainly: the return is provisional and Production refuses it (D-USR-19). */
export function LegalBanner({ legalStatus }: { legalStatus: string }) {
  const { t } = useTranslation('finance');
  if (isSettled(legalStatus)) return null;
  return (
    <Banner variant="warning" live="none" title={t('returns.legal.title', { status: legalStatus })}>
      {t('returns.legal.body')}
    </Banner>
  );
}
