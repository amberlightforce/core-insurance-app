import { useTranslation } from 'react-i18next';

import { StatusPill, type SemanticStatus } from '../../../design-system';
import type { MatrixLevel, MatrixOutcome, MatrixStatus } from './api';

const outcomeSemantic: Record<MatrixOutcome, SemanticStatus> = {
  ALLOW: 'success',
  REFER: 'warning',
  DENY: 'error',
};

const statusSemantic: Record<MatrixStatus, SemanticStatus> = {
  DRAFT: 'info',
  SUBMITTED: 'warning',
  SCHEDULED: 'success',
};

const levelSemantic: Record<MatrixLevel, SemanticStatus> = {
  EU: 'read-only',
  COUNTRY: 'read-only',
  LE: 'disabled',
};

export function OutcomePill({ outcome }: { outcome: MatrixOutcome }) {
  const { t } = useTranslation('channels');
  return (
    <StatusPill
      semantic={outcomeSemantic[outcome]}
      text={t(`matrix.outcome.${outcome}`)}
      announceChanges={false}
    />
  );
}

export function StatusBadge({ status }: { status: MatrixStatus }) {
  const { t } = useTranslation('channels');
  return (
    <StatusPill
      semantic={statusSemantic[status]}
      text={t(`matrix.status.${status}`)}
      announceChanges={false}
    />
  );
}

export function LevelPill({ level }: { level: MatrixLevel }) {
  const { t } = useTranslation('channels');
  return (
    <StatusPill
      semantic={levelSemantic[level]}
      text={t(`matrix.level.${level}`)}
      announceChanges={false}
    />
  );
}
