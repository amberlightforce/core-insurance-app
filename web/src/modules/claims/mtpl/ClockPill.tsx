import { useTranslation } from 'react-i18next';

import { StatusPill } from '../../../design-system';
import { useFormat } from '../../staff/useFormat';
import type { ExposureClockView } from './api';
import { clockState, remainingMs, splitDuration, type ClockState } from './clock';
import styles from './mtpl.module.css';

const semantic = {
  running: 'info',
  dueSoon: 'warning',
  paused: 'read-only',
  met: 'success',
  breached: 'breached',
  cancelled: 'disabled',
} as const satisfies Record<ClockState, string>;

/** One statutory clock: its CMP state as a pill plus the time left (or overdue) against its deadline. */
export function ClockPill({
  clock,
  now,
  hideLabel = false,
}: {
  clock: ExposureClockView;
  now: number;
  hideLabel?: boolean;
}) {
  const { t } = useTranslation('claims');
  const fmt = useFormat();
  const state = clockState(clock, now);
  const left = remainingMs(clock.deadline, now);
  const live = state === 'running' || state === 'dueSoon' || state === 'breached';
  let remaining: string | null = null;
  if (live && left !== null) {
    const d = splitDuration(left);
    const key = left < 0 ? 'overdue' : 'left';
    remaining =
      d.days > 0
        ? t(`mtpl.remaining.${key}Days`, { days: d.days, hours: d.hours })
        : t(`mtpl.remaining.${key}Hours`, { hours: d.hours, minutes: d.minutes });
  }
  return (
    <span className={styles.clock} data-testid={`clock-${clock.instanceId}`} data-state={state}>
      {hideLabel ? null : (
        <span className={styles.clockLabel}>
          {t(`mtpl.clockCode.${clock.clockCode}`, { defaultValue: clock.clockCode })}
        </span>
      )}
      <StatusPill
        semantic={semantic[state]}
        text={t(`mtpl.clockState.${state}`)}
        announceChanges={false}
      />
      {clock.deadline ? (
        <span className={styles.remaining} data-state={state}>
          {t('mtpl.deadline', { when: fmt.dateTime(clock.deadline) })}
          {remaining ? ` · ${remaining}` : ''}
        </span>
      ) : null}
    </span>
  );
}
