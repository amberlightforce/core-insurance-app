import { useTranslation } from 'react-i18next';

import { StatusPill } from '../../design-system';
import { statusSemantic } from './labels';

/** Intermediary, producer-code or CPD status as a pill (colour + icon + text from the status map). */
export function IntermediaryStatusPill({
  status,
  kind = 'status',
}: {
  status: string;
  kind?: 'status' | 'cpd';
}) {
  const { t } = useTranslation('intermediaries');
  return (
    <StatusPill
      semantic={statusSemantic[status] ?? 'info'}
      text={t(`${kind}.${status}`, { defaultValue: status })}
      announceChanges={false}
    />
  );
}
