import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  Banner,
  Select,
  StatusPill,
  TextField,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import staff from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { ClockDrawer } from './ClockDrawer';
import { LegalStatusPill } from './LegalStatus';
import {
  clockSemantic,
  clockViews,
  daysUntil,
  inView,
  isLive,
  isOverdueClock,
  subjectText,
  useClockDefs,
  useClockList,
  type ClockDef,
  type ClockInstance,
  type ClockView,
} from './api';
import styles from './Clocks.module.css';

const ALL = 'ALL';

/** Statutory clocks: open, overdue, paused and closed instances by clock code and subject; a drawer works one clock. */
export function ClockListPage() {
  const { t } = useTranslation('compliance');
  const fmt = useFormat();
  const [view, setView] = useState<ClockView>('OPEN');
  const [code, setCode] = useState(ALL);
  const [subject, setSubject] = useState('');
  const [selected, setSelected] = useState<string | null>(null);
  const [now] = useState(() => Date.now());
  const query = useClockList(code === ALL ? '' : code);
  const defs = useClockDefs();
  const defItems = defs.data?.items;
  const defByCode = useMemo(
    () => new Map<string, ClockDef>((defItems ?? []).map((d) => [d.code, d])),
    [defItems],
  );

  const columns = useMemo<DataColumn<ClockInstance>[]>(
    () => [
      identifierColumn<ClockInstance>('code', t('clocks.columns.code'), (c) => c.clockCode, {
        size: 230,
      }),
      textColumn<ClockInstance>('subject', t('clocks.columns.subject'), subjectText, {
        size: 260,
      }),
      statusColumn<ClockInstance>(
        'status',
        t('clocks.columns.status'),
        (c) => c.status,
        (c) => (
          <StatusPill
            semantic={clockSemantic[c.status] ?? 'disabled'}
            text={t(`clocks.status.${c.status}`, { defaultValue: c.status })}
          />
        ),
        { size: 140 },
      ),
      statusColumn<ClockInstance>(
        'deadline',
        t('clocks.columns.deadline'),
        (c) => c.deadline ?? '',
        (c) => {
          if (!c.deadline) return <span aria-hidden="true">—</span>;
          const days = daysUntil(c.deadline, now);
          const late = isLive(c) && days < 0;
          return (
            <span className={styles.countdown}>
              <span>{fmt.date(c.deadline)}</span>
              {isLive(c) ? (
                <span className={late ? styles.late : 'ds-caption'}>
                  {late
                    ? t('clocks.countdown.late', { count: -days })
                    : t('clocks.countdown.left', { count: days })}
                </span>
              ) : null}
            </span>
          );
        },
        { size: 230 },
      ),
      statusColumn<ClockInstance>(
        'legal',
        t('clocks.columns.legal'),
        (c) => defByCode.get(c.clockCode)?.legalStatus ?? '',
        (c) => <LegalStatusPill status={defByCode.get(c.clockCode)?.legalStatus} />,
        { size: 180 },
      ),
    ],
    [t, fmt, now, defByCode],
  );

  const codes = useMemo(() => [...defByCode.keys()].sort(), [defByCode]);

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('clocks.overline')}
        title={t('clocks.title')}
        description={t('clocks.lead')}
      />
      <Section
        title={t('clocks.list.title')}
        family="brand"
        {...(query.data ? { count: query.data.items?.length ?? 0 } : {})}
      >
        {defs.isError ? (
          <Banner variant="warning" live="none" title={t('clocks.defsFailed.title')}>
            {t('clocks.defsFailed.body')}
          </Banner>
        ) : null}
        <QueryView query={query}>
          {(page) => {
            const items = page.items ?? [];
            const needle = subject.trim().toLowerCase();
            const rows = items
              .filter(
                (c) =>
                  inView(c, view, now) &&
                  (!needle || subjectText(c).toLowerCase().includes(needle)),
              )
              .sort((a, b) => (a.deadline ?? '9999').localeCompare(b.deadline ?? '9999'));
            const current = items.find((c) => c.instanceId === selected);
            return (
              <>
                <div className={styles.filters}>
                  <Select
                    label={t('clocks.filter.view')}
                    options={clockViews.map((v) => ({ id: v, label: t(`clocks.view.${v}`) }))}
                    value={view}
                    onChange={(v) => {
                      if (v) setView(v as ClockView);
                    }}
                  />
                  <Select
                    label={t('clocks.filter.code')}
                    options={[
                      { id: ALL, label: t('clocks.filter.all') },
                      ...codes.map((c) => ({ id: c, label: c })),
                    ]}
                    value={code}
                    onChange={(v) => {
                      if (v) setCode(v);
                    }}
                  />
                  <TextField
                    label={t('clocks.filter.subject')}
                    value={subject}
                    onChange={setSubject}
                  />
                  <span className="ds-caption">
                    {t('clocks.summary', {
                      open: items.filter(isLive).length,
                      overdue: items.filter((c) => isOverdueClock(c, now)).length,
                    })}
                  </span>
                </div>
                <SimpleTable<ClockInstance>
                  aria-label={t('clocks.list.title')}
                  columns={columns}
                  data={rows}
                  getRowId={(c) => c.instanceId}
                  getRowLabel={(c) => c.clockCode}
                  openOnClick
                  onOpen={(c) => {
                    setSelected(c.instanceId);
                  }}
                  emptyState={<p className="ds-caption">{t('clocks.list.empty')}</p>}
                />
                {current ? (
                  <ClockDrawer
                    item={current}
                    def={defByCode.get(current.clockCode)}
                    onClose={() => {
                      setSelected(null);
                    }}
                  />
                ) : null}
              </>
            );
          }}
        </QueryView>
      </Section>
    </div>
  );
}
