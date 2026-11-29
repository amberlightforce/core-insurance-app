import { useTranslation } from 'react-i18next';

import { StatusPill } from '../../../design-system';
import type { RuleSetStatus } from './api';

const semantics = {
  Draft: 'info',
  Submitted: 'pending-approval',
  Approved: 'success',
  Active: 'success',
  Superseded: 'locked',
  Retired: 'disabled',
} as const satisfies Record<RuleSetStatus, string>;

/** The release state of a rule-set version as a pill (the text always names the state, colour is not the signal). */
export function RuleSetStatusPill({ status }: { status: string }) {
  const { t } = useTranslation('underwriting');
  const semantic = (semantics as Record<string, (typeof semantics)[RuleSetStatus]>)[status];
  return (
    <StatusPill
      semantic={semantic ?? 'info'}
      text={t(`rules.status.${status}`, { defaultValue: status })}
      announceChanges={false}
    />
  );
}
