import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';

import { Banner, StatusPill, Timeline, type TimelineEvent } from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import staff from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { clockOf, daysUntil, useComplaint, type ComplaintCase } from './api';
import { useCaseAbilities } from './abilities';
import { ComplaintActions } from './ComplaintActions';
import styles from './Complaints.module.css';

type Semantic = 'disabled' | 'pending-approval' | 'info' | 'success' | 'warning' | 'error';

const statusSemantic: Record<string, Semantic> = {
  RECEIVED: 'info',
  ACKNOWLEDGED: 'info',
  UNDER_INVESTIGATION: 'pending-approval',
  ANSWERED: 'success',
  ESCALATED: 'warning',
  CLOSED: 'disabled',
};

const clockSemantic: Record<string, Semantic> = {
  RUNNING: 'info',
  WARNED: 'warning',
  PAUSED: 'disabled',
  MET: 'success',
  BREACHED: 'error',
};

const objectRoute: Record<string, string> = {
  POLICY: '/policies',
  CLAIM: '/claims',
  PARTY: '/parties',
};

const humanize = (v: string): string => {
  const text = v.replace(/_/g, ' ').toLowerCase();
  return text.charAt(0).toUpperCase() + text.slice(1);
};

/** One complaint: header with the statutory clocks, the reply and its approval, linked objects, timeline, actions. */
export function ComplaintCasePage() {
  const { t } = useTranslation('compliance');
  const { id = '' } = useParams();
  const query = useComplaint(id);
  return (
    <div className={staff.page}>
      <QueryView query={query} notFoundMessage={t('complaints.case.notFound')}>
        {(data) => <CaseBody data={data} />}
      </QueryView>
    </div>
  );
}

function CaseBody({ data }: { data: ComplaintCase }) {
  const { t } = useTranslation('compliance');
  const fmt = useFormat();
  const can = useCaseAbilities(data);
  const c = useMemo(() => data.complaint ?? {}, [data.complaint]);
  const deadlines = data.deadlines ?? [];
  const reply = clockOf(deadlines, 'CMP_COMPLAINT_REPLY');
  const ack = clockOf(deadlines, 'CMP_COMPLAINT_ACK');
  const status = c.status ?? '';
  const replyStatus = (c.replyStatus ?? 'NONE').toUpperCase();
  const outcomeKey = (c.outcome ?? '').toUpperCase();
  const now = useState(() => Date.now())[0];
  const countdown = (deadline: string | undefined, open: boolean) => {
    if (!deadline || !open) return null;
    const days = daysUntil(deadline, now);
    return days < 0
      ? t('complaints.countdown.late', { count: -days })
      : t('complaints.countdown.left', { count: days });
  };
  const clockOpen = (s: string | undefined) => s === 'RUNNING' || s === 'WARNED' || s === 'PAUSED';

  const events = useMemo<TimelineEvent[]>(() => {
    const user = (name: string | undefined) =>
      name ? ({ kind: 'user', id: name, name } as const) : ({ kind: 'system' } as const);
    const list: TimelineEvent[] = [];
    const add = (
      key: string,
      at: string | undefined,
      by: string | undefined,
      action: string,
      family: TimelineEvent['family'],
    ) => {
      if (at) {
        list.push({
          id: key,
          at: new Date(at),
          actor: user(by),
          action,
          category: 'transactions',
          ...(family ? { family } : {}),
        });
      }
    };
    add('received', c.receivedAt, c.createdBy, t('complaints.timeline.received'), 'info');
    add('ack', c.acknowledgedAt, undefined, t('complaints.timeline.acknowledged'), 'info');
    (c.actions ?? []).forEach((a, i) => {
      add(
        `a${String(i)}`,
        a.at,
        a.by,
        `${t(`complaints.stepKind.${a.kind ?? 'OTHER'}`, { defaultValue: humanize(a.kind ?? '') })}${a.note ? `: ${a.note}` : ''}`,
        'brand',
      );
    });
    add('answered', c.answeredAt, c.replyApprovedBy, t('complaints.timeline.answered'), 'success');
    add('closed', c.closedAt, undefined, t('complaints.timeline.closed'), 'neutral');
    return list.sort((a, b) => b.at.getTime() - a.at.getTime());
  }, [c, t]);

  return (
    <>
      <PageHeader
        overline={t('complaints.case.overline')}
        title={t('complaints.case.title')}
        recordId={c.number ?? data.number ?? ''}
        subtitle={
          <>
            <StatusPill
              semantic={statusSemantic[status] ?? 'disabled'}
              text={t(`complaints.status.${status}`, { defaultValue: status || '—' })}
            />
            {c.vulnerable ? (
              <StatusPill semantic="warning" text={t('complaints.case.vulnerable')} />
            ) : null}
          </>
        }
        actions={
          <LinkButton variant="secondary" to="/compliance/complaints">
            {t('complaints.case.back')}
          </LinkButton>
        }
        facts={[
          {
            id: 'category',
            label: t('complaints.columns.category'),
            value: c.category ? humanize(c.category) : t('complaints.case.unclassified'),
          },
          {
            id: 'channel',
            label: t('complaints.columns.channel'),
            value: c.channel ? humanize(c.channel) : '—',
          },
          {
            id: 'received',
            label: t('complaints.columns.received'),
            value: fmt.date(c.receivedAt),
          },
          {
            id: 'reply',
            label: t('complaints.case.replyClock'),
            value: reply?.deadline ? (
              <>
                {fmt.date(reply.deadline)}
                {countdown(reply.deadline, clockOpen(reply.status)) ? (
                  <span className="ds-caption">
                    {' · '}
                    {countdown(reply.deadline, clockOpen(reply.status))}
                  </span>
                ) : null}
              </>
            ) : (
              t('complaints.case.noClock')
            ),
          },
          { id: 'created', label: t('complaints.case.createdBy'), value: c.createdBy ?? '—' },
        ]}
      />
      {c.rulesMissing ? (
        <Banner variant="warning" live="none" title={t('complaints.case.rulesMissing.title')}>
          {t('complaints.case.rulesMissing.body')}
        </Banner>
      ) : null}
      {can.pending && !can.ownReply ? (
        <Banner variant="info" live="none" title={t('complaints.case.awaiting.title')}>
          {t('complaints.case.awaiting.body', { author: c.replyAuthor ?? '—' })}
        </Banner>
      ) : null}
      {replyStatus === 'RETURNED' ? (
        <Banner variant="warning" live="none" title={t('complaints.case.returned.title')}>
          {t('complaints.case.returned.body')}
        </Banner>
      ) : null}
      <Section title={t('complaints.case.actionsTitle')}>
        <ComplaintActions data={data} />
      </Section>
      <Section title={t('complaints.case.description')}>
        <p className={styles.description}>{c.description ?? '—'}</p>
      </Section>
      <Section title={t('complaints.case.clocks')} count={deadlines.length}>
        <ul className={styles.clockList}>
          {[reply, ack].map((d, i) => {
            const code = i === 0 ? 'CMP_COMPLAINT_REPLY' : 'CMP_COMPLAINT_ACK';
            return (
              <li key={code}>
                <strong>{t(`complaints.clock.${code}`)}</strong>
                {d ? (
                  <>
                    <StatusPill
                      semantic={clockSemantic[d.status ?? ''] ?? 'disabled'}
                      text={t(`complaints.clockStatus.${d.status ?? ''}`, {
                        defaultValue: d.status ?? '—',
                      })}
                    />
                    <span>{fmt.date(d.deadline)}</span>
                    <span className="ds-caption">
                      {countdown(d.deadline, clockOpen(d.status)) ?? ''}
                    </span>
                  </>
                ) : (
                  <span className="ds-caption">{t('complaints.clock.undefined')}</span>
                )}
              </li>
            );
          })}
        </ul>
      </Section>
      <Section title={t('complaints.reply.title')}>
        {replyStatus === 'NONE' && !c.replyText ? (
          <p className="ds-caption">{t('complaints.reply.none')}</p>
        ) : (
          <div className={styles.stack}>
            <dl className={styles.facts}>
              <dt>{t('complaints.reply.status')}</dt>
              <dd>{t(`complaints.replyStatus.${replyStatus}`, { defaultValue: replyStatus })}</dd>
              <dt>{t('complaints.reply.outcome')}</dt>
              <dd>
                {outcomeKey
                  ? t(`complaints.outcome.${outcomeKey}`, { defaultValue: c.outcome })
                  : '—'}
              </dd>
              <dt>{t('complaints.reply.redress')}</dt>
              <dd>{c.redressAmount ?? '—'}</dd>
              <dt>{t('complaints.reply.author')}</dt>
              <dd>{c.replyAuthor ?? '—'}</dd>
              <dt>{t('complaints.reply.approver')}</dt>
              <dd>{c.replyApprovedBy ?? '—'}</dd>
              <dt>{t('complaints.reply.rootCause')}</dt>
              <dd>{c.rootCause ?? '—'}</dd>
            </dl>
            {c.replyText ? (
              <blockquote className={styles.replyText}>{c.replyText}</blockquote>
            ) : null}
          </div>
        )}
      </Section>
      <Section title={t('complaints.case.linked')} count={(c.links ?? []).length}>
        {(c.links ?? []).length === 0 ? (
          <p className="ds-caption">{t('complaints.case.noLinks')}</p>
        ) : (
          <ul className={styles.objects}>
            {(c.links ?? []).map((l) => {
              const base = objectRoute[l.type];
              return (
                <li key={`${l.module}:${l.type}:${l.id}`}>
                  {t(`complaints.link.${l.type}`, { defaultValue: humanize(l.type) })}{' '}
                  {base ? (
                    <Link to={`${base}/${l.id}`} className="ds-mono">
                      {l.id}
                    </Link>
                  ) : (
                    <span className="ds-mono">{l.id}</span>
                  )}
                </li>
              );
            })}
          </ul>
        )}
      </Section>
      <Section title={t('complaints.case.timeline')} count={events.length}>
        <Timeline aria-label={t('complaints.case.timeline')} events={events} showFilter={false} />
      </Section>
    </>
  );
}
