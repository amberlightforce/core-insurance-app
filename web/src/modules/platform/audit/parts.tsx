import { useTranslation } from 'react-i18next';

import { StatusPill } from '../../../design-system';

const semantic = { Succeeded: 'success', Rejected: 'warning', Failed: 'error' } as const;

export function OutcomePill({ outcome }: { outcome: string }) {
  const { t } = useTranslation('platform');
  const known = outcome in semantic;
  return (
    <StatusPill
      semantic={known ? semantic[outcome as keyof typeof semantic] : 'read-only'}
      text={known ? t(`audit.outcome.${outcome}`) : outcome}
      announceChanges={false}
    />
  );
}
