import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Button,
  EmptyState,
  SegmentedControl,
  Select,
  StatusPill,
  TextField,
  announce,
  dateColumn,
  moneyColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useReturnCommand, useReturns } from './api';
import { ReconciliationPill, ReturnStagePill } from './ReturnParts';
import {
  codeOf,
  detailPath,
  type ReturnKind,
  type ReturnListItem,
  type ReturnStatus,
} from './types';

const periodPattern = /^\d{4}-(0[1-9]|1[0-2])$/;
const statuses: ReturnStatus[] = ['DRAFT', 'REVIEWED', 'FILED', 'PAID'];

/** Computes (or refreshes) the return of one period from the ledger; a filed one is amended as a new version. */
function Recalculate({ kind }: { kind: ReturnKind }) {
  const { t } = useTranslation('finance');
  const navigate = useNavigate();
  const { keyFor, release } = useIdempotencyKey();
  const [period, setPeriod] = useState('');
  const [code, setCode] = useState(kind === 'tax' ? 'IPT' : '');
  const [tried, setTried] = useState(false);
  const mutation = useReturnCommand(kind, 'recalculate');
  const periodOk = periodPattern.test(period.trim());
  const codeOk = code.trim() !== '';
  const run = () => {
    setTried(true);
    if (!periodOk || !codeOk) return;
    const body =
      kind === 'tax'
        ? { period: period.trim(), taxCode: code.trim().toUpperCase() }
        : { period: period.trim(), levyType: code.trim().toUpperCase() };
    mutation.mutate(
      { body, key: keyFor(body) },
      {
        onSuccess: (response) => {
          release();
          announce(t('returns.recalculate.done', { period: body.period }));
          void navigate(detailPath(kind, response.return.returnId));
        },
      },
    );
  };
  return (
    <form
      noValidate
      className={styles.stack}
      aria-label={t('returns.recalculate.title')}
      onSubmit={(event) => {
        event.preventDefault();
        run();
      }}
    >
      <p className={styles.muted}>{t(`returns.recalculate.lead.${kind}`)}</p>
      <div className={styles.row}>
        <TextField
          label={t('returns.period')}
          helperText={t('returns.periodHelp')}
          mono
          value={period}
          onChange={setPeriod}
          errorMessage={tried && !periodOk ? t('returns.periodInvalid') : undefined}
        />
        <TextField
          label={t(`returns.code.${kind}`)}
          helperText={t(`returns.codeHelp.${kind}`)}
          mono
          maxLength={32}
          value={code}
          onChange={setCode}
          errorMessage={tried && !codeOk ? t('returns.codeRequired') : undefined}
        />
      </div>
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('returns.recalculate.failed')} />
      ) : null}
      <div className={styles.actions}>
        <Button variant="primary" isLoading={mutation.isPending} onPress={run}>
          {t('returns.recalculate.submit')}
        </Button>
      </div>
    </form>
  );
}

/** Tax (IPT) and levy returns of the legal entity, one version per row; amendments are new versions (fin.TaxReturn.list, fin.LevyReturn.list). */
export function ReturnsListPage() {
  const { t } = useTranslation('finance');
  const navigate = useNavigate();
  const [kind, setKind] = useState<ReturnKind>('tax');
  const [period, setPeriod] = useState('');
  const [status, setStatus] = useState<ReturnStatus | ''>('');
  const validPeriod = period.trim() === '' || periodPattern.test(period.trim());
  const query = useReturns(kind, { period: validPeriod ? period.trim() : '', status });

  const columns: DataColumn<ReturnListItem>[] = [
    textColumn<ReturnListItem>('period', t('returns.period'), (r) => r.period, { size: 110 }),
    textColumn<ReturnListItem>('code', t(`returns.code.${kind}`), (r) => codeOf(r), { size: 120 }),
    textColumn<ReturnListItem>(
      'version',
      t('returns.version'),
      (r) =>
        r.supersededByReturnId
          ? t('returns.supersededVersion', { n: r.versionNo })
          : `v${String(r.versionNo)}`,
      { size: 150 },
    ),
    statusColumn<ReturnListItem>(
      'stage',
      t('returns.statusLabel'),
      (r) => r.status,
      (r) => <ReturnStagePill stage={r.status} />,
    ),
    statusColumn<ReturnListItem>(
      'recon',
      t('returns.reconciliation'),
      (r) => r.reconciliation,
      (r) => <ReconciliationPill value={r.reconciliation} />,
    ),
    statusColumn<ReturnListItem>(
      'provisional',
      t('returns.legal.column'),
      (r) => (r.provisional ? 'provisional' : 'settled'),
      (r) =>
        r.provisional ? (
          <StatusPill
            semantic="warning"
            text={t('returns.legal.provisional')}
            announceChanges={false}
          />
        ) : (
          <StatusPill
            semantic="success"
            text={t('returns.legal.settled')}
            announceChanges={false}
          />
        ),
    ),
    moneyColumn<ReturnListItem>('net', t('returns.netPayable'), (r) => r.netPayable, {
      currency: 'EUR',
    }),
    dateColumn<ReturnListItem>('filed', t('returns.filedAt'), (r) => r.filedAt ?? null),
  ];

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        title={t('returns.title')}
        overline={t('overline')}
        description={t('returns.lead')}
        actions={
          <LinkButton variant="secondary" to="/finance">
            {t('ops.back')}
          </LinkButton>
        }
      />
      <div className={styles.grid}>
        <Section title={t('returns.filters')} family="brand">
          <div className={styles.stack}>
            <SegmentedControl
              aria-label={t('returns.kind')}
              value={kind}
              onChange={(v) => {
                setKind(v === 'levy' ? 'levy' : 'tax');
              }}
              options={[
                { id: 'tax', label: t('returns.kindTax') },
                { id: 'levy', label: t('returns.kindLevy') },
              ]}
            />
            <div className={styles.row}>
              <TextField
                label={t('returns.period')}
                helperText={t('returns.periodHelp')}
                mono
                value={period}
                onChange={setPeriod}
                errorMessage={validPeriod ? undefined : t('returns.periodInvalid')}
              />
              <Select
                label={t('returns.statusLabel')}
                value={status === '' ? 'ALL' : status}
                onChange={(v) => {
                  setStatus(v && v !== 'ALL' ? (v as ReturnStatus) : '');
                }}
                options={[
                  { id: 'ALL', label: t('returns.allStatuses') },
                  ...statuses.map((s) => ({ id: s, label: t(`returns.stage.${s}`) })),
                ]}
              />
            </div>
          </div>
        </Section>
        <Section title={t('returns.recalculate.title')} family="teal">
          <Recalculate key={kind} kind={kind} />
        </Section>
      </div>
      <Section title={t(`returns.listTitle.${kind}`)} family="plum">
        <div className={styles.stack}>
          <QueryView query={query}>
            {(page) =>
              page.items.length === 0 ? (
                <EmptyState
                  kind="first-use"
                  illustration={<></>}
                  headingLevel={3}
                  headline={t('returns.emptyTitle')}
                  description={t('returns.emptyBody')}
                />
              ) : (
                <SimpleTable<ReturnListItem>
                  aria-label={t(`returns.listTitle.${kind}`)}
                  columns={columns}
                  data={page.items}
                  getRowId={(r) => r.returnId}
                  getRowLabel={(r) => `${codeOf(r)} ${r.period}`}
                  onOpen={(r) => {
                    void navigate(detailPath(kind, r.returnId));
                  }}
                />
              )
            }
          </QueryView>
        </div>
      </Section>
    </div>
  );
}
