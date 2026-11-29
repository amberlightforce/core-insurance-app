import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import type { JobView, QuoteVersionView } from '../../api/types';
import {
  Select,
  Switch,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../design-system';
import { LinkButton } from '../staff/LinkButton';
import { PageHeader, Section } from '../staff/PageHeader';
import { QueryView } from '../staff/QueryView';
import { SimpleTable } from '../staff/SimpleTable';
import { useFormat } from '../staff/useFormat';
import { compareVersions, type CompareRow } from './compareVersions';
import { JobStatePill } from './JobStatePill';
import { useQuoteJob } from './jobsApi';
import { QuoteActions } from './QuoteActions';
import styles from './Quotes.module.css';
import staff from '../staff/staff.module.css';

/** Version compare: two pickers and a field-level table (changed rows first-class, unchanged on request). */
function VersionCompare({ job }: { job: JobView }) {
  const { t } = useTranslation('quote');
  const versions = useMemo(
    () => [...job.versions].sort((a, b) => a.versionNo - b.versionNo),
    [job.versions],
  );
  const last = versions.at(-1)?.versionNo ?? null;
  const prev = versions.length > 1 ? (versions.at(-2)?.versionNo ?? null) : null;
  const [leftNo, setLeftNo] = useState<number | null>(prev);
  const [rightNo, setRightNo] = useState<number | null>(last);
  const [showAll, setShowAll] = useState(false);
  const left = versions.find((v) => v.versionNo === leftNo);
  const right = versions.find((v) => v.versionNo === rightNo);
  const rows = useMemo<CompareRow[]>(
    () => (left && right ? compareVersions(left, right) : []),
    [left, right],
  );
  const shown = showAll ? rows : rows.filter((r) => r.changed);
  const changedCount = rows.filter((r) => r.changed).length;

  const options = versions.map((v) => ({
    id: String(v.versionNo),
    label: t('quotes.compare.version', { no: v.versionNo }),
  }));
  const columns = useMemo<DataColumn<CompareRow>[]>(
    () => [
      textColumn<CompareRow>(
        'group',
        t('quotes.compare.group'),
        (r) => t(`quotes.compare.groups.${r.group}`),
        {
          size: 120,
        },
      ),
      identifierColumn<CompareRow>('path', t('quotes.compare.field'), (r) => r.path, { size: 340 }),
      statusColumn<CompareRow>(
        'left',
        t('quotes.compare.version', { no: leftNo ?? '' }),
        (r) => r.left,
        (r) => <span className={r.changed ? styles.changed : undefined}>{r.left ?? '—'}</span>,
        { size: 200 },
      ),
      statusColumn<CompareRow>(
        'right',
        t('quotes.compare.version', { no: rightNo ?? '' }),
        (r) => r.right,
        (r) => <span className={r.changed ? styles.changed : undefined}>{r.right ?? '—'}</span>,
        { size: 200 },
      ),
    ],
    [t, leftNo, rightNo],
  );

  if (versions.length < 2) return <p className="ds-caption">{t('quotes.compare.needTwo')}</p>;
  return (
    <div>
      <div className={styles.pickers}>
        <Select
          label={t('quotes.compare.left')}
          value={leftNo === null ? null : String(leftNo)}
          onChange={(v) => {
            setLeftNo(v === null ? null : Number(v));
          }}
          options={options}
        />
        <Select
          label={t('quotes.compare.right')}
          value={rightNo === null ? null : String(rightNo)}
          onChange={(v) => {
            setRightNo(v === null ? null : Number(v));
          }}
          options={options}
        />
        <Switch isSelected={showAll} onChange={setShowAll}>
          {t('quotes.compare.showUnchanged')}
        </Switch>
      </div>
      <p className="ds-caption" role="status">
        {t('quotes.compare.summary', { count: changedCount })}
      </p>
      <SimpleTable<CompareRow>
        aria-label={t('quotes.compare.table')}
        columns={columns}
        data={shown}
        getRowId={(r) => `${r.group}:${r.path}`}
        getRowLabel={(r) => r.path}
        emptyState={<p className="ds-caption">{t('quotes.compare.identical')}</p>}
      />
    </div>
  );
}

/** `/policies/quotes/:jobId`: a quote job with its versions, row actions and the version compare. */
export function QuoteJobPage() {
  const { t } = useTranslation('quote');
  const fmt = useFormat();
  const { jobId = '' } = useParams();
  const query = useQuoteJob(jobId);

  const versionColumns = useMemo<DataColumn<QuoteVersionView>[]>(
    () => [
      textColumn<QuoteVersionView>(
        'no',
        t('quotes.versions.no'),
        (v) => `v${String(v.versionNo)}`,
        {
          size: 80,
        },
      ),
      textColumn<QuoteVersionView>(
        'state',
        t('quotes.versions.state'),
        (v) => t(`quotes.versionStates.${v.state}`),
        {
          size: 120,
        },
      ),
      textColumn<QuoteVersionView>('total', t('quotes.versions.total'), (v) => fmt.money(v.total), {
        size: 120,
      }),
      textColumn<QuoteVersionView>(
        'quoted',
        t('quotes.versions.quotedAt'),
        (v) => fmt.dateTime(v.quotedAt),
        {
          size: 160,
        },
      ),
      textColumn<QuoteVersionView>(
        'valid',
        t('quotes.versions.validUntil'),
        (v) => fmt.date(v.validUntil),
        {
          size: 120,
        },
      ),
    ],
    [t, fmt],
  );

  return (
    <div className={styles.page}>
      <QueryView query={query} notFoundMessage={t('quotes.job.notFound')}>
        {({ job }) => (
          <>
            <PageHeader
              title={t('quotes.job.title', { number: job.jobNumber })}
              overline={t('quotes.overline')}
              subtitle={<JobStatePill state={job.state} />}
              facts={[
                { id: 'product', label: t('quotes.job.product'), value: job.productCode },
                { id: 'producer', label: t('quotes.job.producer'), value: job.producerCode ?? '—' },
                {
                  id: 'total',
                  label: t('quotes.job.total'),
                  value: fmt.money(
                    job.versions.find((v) => v.versionNo === job.currentVersionNo)?.total,
                  ),
                },
                {
                  id: 'effective',
                  label: t('quotes.job.effective'),
                  value: fmt.date(job.effectiveAt),
                },
              ]}
              actions={
                <LinkButton variant="secondary" to="/policies/quotes">
                  {t('quotes.job.back')}
                </LinkButton>
              }
            >
              <QuoteActions
                size="md"
                job={{
                  jobId: job.jobId,
                  jobNumber: job.jobNumber,
                  state: job.state,
                  currentVersionNo: job.currentVersionNo,
                  recordVersion: job.recordVersion,
                }}
              />
            </PageHeader>
            <div className={staff.stack}>
              <Section title={t('quotes.versions.title')} count={job.versions.length}>
                <SimpleTable<QuoteVersionView>
                  aria-label={t('quotes.versions.table')}
                  columns={versionColumns}
                  data={job.versions}
                  getRowId={(v) => v.quoteId}
                  getRowLabel={(v) => `v${String(v.versionNo)}`}
                />
              </Section>
              <Section title={t('quotes.compare.title')}>
                <VersionCompare job={job} />
              </Section>
            </div>
          </>
        )}
      </QueryView>
    </div>
  );
}
