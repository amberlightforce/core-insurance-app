import { useTranslation } from 'react-i18next';

import { StatusPill, type SemanticStatus } from '../../../design-system';
import type { BreakState, ReconRun } from './api';

const breakSemantic: Record<BreakState, SemanticStatus> = {
  OPEN: 'error',
  ACCEPTED: 'warning',
  RESOLVED: 'success',
};

export function BreakStatePill({ state }: { state: BreakState }) {
  const { t } = useTranslation('finance');
  return (
    <StatusPill
      semantic={breakSemantic[state]}
      text={t(`recon.breakState.${state}`)}
      announceChanges={false}
    />
  );
}

export function RunStatePill({ state }: { state: ReconRun['state'] }) {
  const { t } = useTranslation('finance');
  return (
    <StatusPill
      semantic={state === 'CLEAN' ? 'success' : 'error'}
      text={t(`recon.runState.${state}`)}
      announceChanges={false}
    />
  );
}
