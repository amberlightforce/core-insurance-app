import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Button,
  Select,
  TextField,
  identifierColumn,
  statusColumn,
  textColumn,
  toast,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import staff from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import styles from '../submissions/Submissions.module.css';
import { returnStatuses, useReturnCommand, useReturns, type AnnualReturnView } from './api';
import { LegalStatusPill, ReturnOverduePill, ReturnStatusPill } from './StatusPills';

const ALL = 'ALL';
const year = /^\d{4}$/;

/** Annual returns: filter, overdue markers, and the generate form (the server reads the policy source). */
export function ReturnsListPage() {
  const { t } = useTranslation('compliance');
  const fmt = useFormat();
  const navigate = useNavigate();
  const { keyFor, release } = useIdempotencyKey();
  const run = useReturnCommand();
  const [status, setStatus] = useState(ALL);
  const [period, setPeriod] = useState('');
  const query = useReturns({
    status: status === ALL ? '' : status,
    returnType: '',
    referencePeriod: period.trim(),
  });

  const [gPeriod, setGPeriod] = useState('');
  const [gNote, setGNote] = useState('');
  const [tried, setTried] = useState(false);
  const invalid = !year.test(gPeriod.trim());

  const generate = () => {
    setTried(true);
    if (invalid) return;
    const command = {
      name: 'generate' as const,
      body: {
        returnType: 'A1004',
        referencePeriod: gPeriod.trim(),
        ...(gNote.trim() ? { note: gNote.trim() } : {}),
      },
    };
    run.mutate(
      { command, key: keyFor(command) },
      {
        onSuccess: ({ annualReturn }) => {
          release();
          toast.success({ title: t('returns.generated'), description: annualReturn.number });
          void navigate(`/compliance/returns/${annualReturn.returnId}`);
        },
      },
    );
  };

  const columns = useMemo<DataColumn<AnnualReturnView>[]>(
    () => [
      identifierColumn<AnnualReturnView>('number', t('returns.columns.number'), (r) => r.number, {
        size: 170,
      }),
      textColumn<AnnualReturnView>('type', t('returns.columns.type'), (r) => r.returnType, {
        size: 100,
      }),
      textColumn<AnnualReturnView>(
        'period',
        t('returns.columns.period'),
        (r) => r.referencePeriod,
        { size: 100 },
      ),
      statusColumn<AnnualReturnView>(
        'status',
        t('returns.columns.status'),
        (r) => r.status,
        (r) => <ReturnStatusPill status={r.status} />,
        { size: 160 },
      ),
      textColumn<AnnualReturnView>(
        'records',
        t('returns.columns.records'),
        (r) => String(r.recordCount),
        { size: 100 },
      ),
      textColumn<AnnualReturnView>(
        'blocking',
        t('returns.columns.blocking'),
        (r) => String(r.blockingCount),
        { size: 110 },
      ),
      statusColumn<AnnualReturnView>(
        'legal',
        t('returns.columns.legal'),
        (r) => r.rulesLegalStatus,
        (r) => <LegalStatusPill status={r.rulesLegalStatus} />,
        { size: 150 },
      ),
      textColumn<AnnualReturnView>(
        'due',
        t('returns.columns.due'),
        (r) => (r.dueDate ? fmt.date(r.dueDate) : '—'),
        { size: 120 },
      ),
      statusColumn<AnnualReturnView>(
        'overdue',
        t('returns.columns.overdue'),
        (r) => (r.overdue ? 'OVERDUE' : ''),
        (r) => (r.overdue ? <ReturnOverduePill /> : <span aria-hidden="true">—</span>),
        { size: 120 },
      ),
    ],
    [t, fmt],
  );

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('returns.overline')}
        title={t('returns.title')}
        description={t('returns.lead')}
        actions={
          <LinkButton variant="secondary" to="/compliance/returns/enfia">
            {t('returns.enfiaLink')}
          </LinkButton>
        }
      />
      <Section
        title={t('returns.list.title')}
        family="brand"
        {...(query.data ? { count: query.data.items.length } : {})}
      >
        <div className={styles.filters}>
          <Select
            label={t('returns.filter.status')}
            options={[
              { id: ALL, label: t('returns.filter.all') },
              ...returnStatuses.map((s) => ({ id: s, label: t(`returns.status.${s}`) })),
            ]}
            value={status}
            onChange={(v) => {
              if (v) setStatus(v);
            }}
          />
          <TextField label={t('returns.filter.period')} mono value={period} onChange={setPeriod} />
        </div>
        <QueryView query={query}>
          {(page) => (
            <SimpleTable<AnnualReturnView>
              aria-label={t('returns.list.title')}
              columns={columns}
              data={page.items}
              getRowId={(r) => r.returnId}
              getRowLabel={(r) => r.number}
              onOpen={(r) => {
                void navigate(`/compliance/returns/${r.returnId}`);
              }}
              emptyState={<p className="ds-caption">{t('returns.list.empty')}</p>}
            />
          )}
        </QueryView>
      </Section>
      <Section title={t('returns.generate.title')} family="info">
        <form
          className={styles.form}
          noValidate
          onSubmit={(event) => {
            event.preventDefault();
            generate();
          }}
        >
          <p className={staff.muted}>{t('returns.generate.lead')}</p>
          <TextField
            label={t('returns.generate.period')}
            helperText={t('returns.generate.periodHelp')}
            isRequired
            mono
            value={gPeriod}
            onChange={setGPeriod}
            errorMessage={tried && invalid ? t('returns.yearInvalid') : undefined}
          />
          <TextField label={t('returns.note')} value={gNote} onChange={setGNote} />
          <div className={styles.actions}>
            <Button type="submit" variant="primary" isLoading={run.isPending}>
              {t('returns.generate.submit')}
            </Button>
          </div>
          {run.isError ? <ProblemBanner error={run.error} /> : null}
        </form>
      </Section>
    </div>
  );
}
