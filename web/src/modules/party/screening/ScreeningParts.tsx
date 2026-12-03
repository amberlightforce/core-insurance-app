import { useTranslation } from 'react-i18next';

import { StatusPill, type StatusRef } from '../../../design-system';
import type { ScreeningStatus } from './api';

const statusRef: Record<ScreeningStatus, StatusRef> = {
  OPEN: { entity: 'screeningResult', state: 'potentialHit' },
  PENDING_APPROVAL: { semantic: 'pending-approval' },
  CLEARED: { entity: 'screeningResult', state: 'clear' },
  TRUE_MATCH: { entity: 'screeningResult', state: 'trueMatch' },
};

/** A case status on the shared status map: the colour and icon are the map's, the word is the case's own. */
export function CaseStatusPill({ status }: { status: ScreeningStatus }) {
  const { t } = useTranslation('party');
  return (
    <StatusPill
      {...statusRef[status]}
      text={t(`screening.status.${status}`)}
      announceChanges={false}
    />
  );
}
