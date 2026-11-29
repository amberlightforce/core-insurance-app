import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { hasAnyRole } from '../../../auth/roles';
import {
  Banner,
  Button,
  Drawer,
  StatusPill,
  Timeline,
  type TimelineEvent,
} from '../../../design-system';
import { useDevSession } from '../../../dev-auth/devAuth';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { useFormat } from '../../staff/useFormat';
import { ClockCommandDialog, type ClockAction } from './ClockCommandDialog';
import { LegalStatusPill } from './LegalStatus';
import {
  clockSemantic,
  daysUntil,
  isLive,
  isUnconfirmed,
  subjectText,
  useClock,
  type ClockDef,
  type ClockInstance,
} from './api';
import styles from './Clocks.module.css';

/** The clock commands are administration (permissions cmp.Clock.pause/resume/extend/stop/cancel: Platform.Admin). */
const commandRoles = ['Platform.Admin'] as const;

/** One clock: deadline, legal status of its value, the history the instance carries, and the commands. */
export function ClockDrawer({
  item,
  def,
  onClose,
}: {
  item: ClockInstance;
  def: ClockDef | undefined;
  onClose: () => void;
}) {
  const { t } = useTranslation('compliance');
  const fmt = useFormat();
  const query = useClock(item.instanceId);
  const clock: ClockInstance = query.data?.instances[0] ?? item;
  const [action, setAction] = useState<ClockAction | null>(null);
  const roles = useDevSession()?.user.roles ?? [];
  const canCommand = hasAnyRole(roles, commandRoles);
  const [now] = useState(() => Date.now());
  const live = isLive(clock);
  const days = clock.deadline ? daysUntil(clock.deadline, now) : null;
  const late = live && days !== null && days < 0;

  const events = useMemo<TimelineEvent[]>(() => {
    const list: TimelineEvent[] = [];
    const add = (
      id: string,
      at: string | undefined,
      text: string,
      family: TimelineEvent['family'],
    ) => {
      if (at) {
        list.push({
          id,
          at: new Date(at),
          actor: { kind: 'system' },
          action: text,
          category: 'transactions',
          ...(family ? { family } : {}),
        });
      }
    };
    add('started', clock.startedAt, t('clocks.history.started'), 'info');
    add('paused', clock.pausedAt, t('clocks.history.paused'), 'warning');
    add(
      'closed',
      clock.closedAt,
      t(`clocks.history.closed.${clock.status}`, {
        defaultValue: t('clocks.history.closedGeneric'),
      }),
      clock.status === 'BREACHED' ? 'danger' : 'neutral',
    );
    return list.sort((a, b) => b.at.getTime() - a.at.getTime());
  }, [clock, t]);

  const button = (
    name: ClockAction,
    enabled: boolean,
    variant: 'primary' | 'secondary' | 'ghost' = 'secondary',
  ) =>
    enabled ? (
      <Button
        key={name}
        variant={variant}
        onPress={() => {
          setAction(name);
        }}
      >
        {t(`clocks.actions.${name}.button`)}
      </Button>
    ) : null;

  const buttons = [
    button('pause', clock.status === 'RUNNING' || clock.status === 'WARNED'),
    button('resume', clock.status === 'PAUSED', 'primary'),
    button('extend', live && def?.extendable === true),
    button('stop', live),
    button('cancel', live, 'ghost'),
  ].filter(Boolean);

  return (
    <Drawer
      isOpen
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      title={clock.clockCode}
      width={400}
    >
      <div className={styles.stack}>
        <div className={styles.summary}>
          <StatusPill
            semantic={clockSemantic[clock.status] ?? 'disabled'}
            text={t(`clocks.status.${clock.status}`, { defaultValue: clock.status })}
          />
          {late ? <StatusPill semantic="error" text={t('clocks.overdue')} /> : null}
          <LegalStatusPill status={def?.legalStatus} />
        </div>
        {def?.name ? <p>{def.name}</p> : null}
        {isUnconfirmed(def?.legalStatus) ? (
          <Banner variant="warning" live="none" title={t('clocks.legal.bannerTitle')}>
            {t('clocks.legal.bannerBody')}
          </Banner>
        ) : null}
        {query.isError ? (
          <ProblemBanner error={query.error} title={t('clocks.drawer.failed')} />
        ) : null}
        <dl className={styles.facts}>
          <dt>{t('clocks.columns.subject')}</dt>
          <dd>{subjectText(clock)}</dd>
          <dt>{t('clocks.drawer.kind')}</dt>
          <dd>{clock.kind ? t(`clocks.kind.${clock.kind}`) : '—'}</dd>
          <dt>{t('clocks.columns.deadline')}</dt>
          <dd>
            {fmt.dateTime(clock.deadline)}
            {live && days !== null ? (
              <>
                {' · '}
                <span className={late ? styles.late : 'ds-caption'}>
                  {late
                    ? t('clocks.countdown.late', { count: -days })
                    : t('clocks.countdown.left', { count: days })}
                </span>
              </>
            ) : null}
          </dd>
          <dt>{t('clocks.drawer.started')}</dt>
          <dd>{fmt.dateTime(clock.startedAt)}</dd>
          {clock.pausedAt ? (
            <>
              <dt>{t('clocks.drawer.pausedAt')}</dt>
              <dd>{fmt.dateTime(clock.pausedAt)}</dd>
            </>
          ) : null}
          {clock.closedAt ? (
            <>
              <dt>{t('clocks.drawer.closedAt')}</dt>
              <dd>
                {fmt.dateTime(clock.closedAt)}
                {clock.outcome ? ` · ${clock.outcome}` : ''}
                {clock.metLate ? ` · ${t('clocks.drawer.metLate')}` : ''}
              </dd>
            </>
          ) : null}
          <dt>{t('clocks.drawer.duration')}</dt>
          <dd>{def?.duration ?? '—'}</dd>
          <dt>{t('clocks.drawer.source')}</dt>
          <dd>{def?.source ?? '—'}</dd>
          <dt>{t('clocks.drawer.version')}</dt>
          <dd>{clock.valueVersion ?? '—'}</dd>
        </dl>
        <h3 className="ds-h4">{t('clocks.drawer.history')}</h3>
        <Timeline aria-label={t('clocks.drawer.history')} events={events} showFilter={false} />
        {live ? (
          canCommand ? (
            <div className={styles.actions}>{buttons}</div>
          ) : (
            <p className="ds-caption">{t('clocks.actions.adminOnly')}</p>
          )
        ) : (
          <p className="ds-caption">{t('clocks.actions.closed')}</p>
        )}
      </div>
      {action ? (
        <ClockCommandDialog
          action={action}
          clock={clock}
          def={def}
          onClose={() => {
            setAction(null);
          }}
        />
      ) : null}
    </Drawer>
  );
}
