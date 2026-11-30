import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  EmptyState,
  Select,
  TextField,
  announce,
  identifierColumn,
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
import {
  currentMonth,
  periodPattern,
  useReconBreaks,
  useReconDetail,
  useRunRecon,
  type BreakState,
  type ReconBreak,
  type ReconCurrencyTotal,
  type ReconDefinition,
  type ReconRun,
} from './api';
import { AcceptBreaksDialog } from './ReconDialogs';
import { BreakStatePill, RunStatePill } from './ReconParts';
import { isDifference, rowMoneyColumn } from './reconColumns';

const states: BreakState[] = ['OPEN', 'ACCEPTED', 'RESOLVED'];

/** Source amount, ledger amount and difference of one definition's latest run, one row per currency. */
function CurrencyTable({ run }: { run: ReconRun }) {
  const { t } = useTranslation('finance');
  const columns = useMemo<DataColumn<ReconCurrencyTotal>[]>(
    () => [
      textColumn<ReconCurrencyTotal>('currency', t('recon.currency'), (c) => c.currency, {
        size: 100,
      }),
      rowMoneyColumn<ReconCurrencyTotal>(
        'source',
        t('recon.sourceAmount'),
        (c) => c.sourceAmount,
        (c) => c.currency,
      ),
      rowMoneyColumn<ReconCurrencyTotal>(
        'ledger',
        t('recon.ledgerAmount'),
        (c) => c.ledgerAmount,
        (c) => c.currency,
      ),
      rowMoneyColumn<ReconCurrencyTotal>(
        'difference',
        t('recon.difference'),
        (c) => c.difference,
        (c) => c.currency,
        { adverse: (c) => isDifference(c.difference) },
      ),
      textColumn<ReconCurrencyTotal>('counts', t('recon.counts'), (c) =>
        t('recon.countsValue', { source: c.sourceCount ?? '—', ledger: c.ledgerCount }),
      ),
    ],
    [t],
  );
  return (
    <SimpleTable<ReconCurrencyTotal>
      aria-label={t('recon.totalsTitle', { definition: run.definition })}
      columns={columns}
      data={run.currencies}
      getRowId={(c) => c.currency}
      getRowLabel={(c) => c.currency}
    />
  );
}

function RunHistory({ runs }: { runs: ReconRun[] }) {
  const { t } = useTranslation('finance');
  const columns = useMemo<DataColumn<ReconRun>[]>(
    () => [
      textColumn<ReconRun>('runNo', t('recon.runNo'), (r) => `#${String(r.runNo)}`, { size: 90 }),
      statusColumn<ReconRun>(
        'state',
        t('recon.runStateLabel'),
        (r) => r.state,
        (r) => <RunStatePill state={r.state} />,
        { size: 150 },
      ),
      textColumn<ReconRun>('open', t('recon.openBreaks'), (r) => String(r.openBreaks), {
        size: 120,
      }),
      textColumn<ReconRun>('by', t('recon.ranBy'), (r) => r.ranBy),
      textColumn<ReconRun>('at', t('recon.ranAt'), (r) => r.ranAt),
    ],
    [t],
  );
  return (
    <SimpleTable<ReconRun>
      aria-label={t('recon.history')}
      columns={columns}
      data={runs}
      getRowId={(r) => r.runId}
      getRowLabel={(r) => `#${String(r.runNo)}`}
    />
  );
}

/** Reconciliation (fin.Reconciliation.*, fin.Close.acceptBreak): source totals against the ledger per month, and their breaks. */
export function ReconListPage() {
  const { t } = useTranslation('finance');
  const navigate = useNavigate();
  const { keyFor, release } = useIdempotencyKey();
  const [period, setPeriod] = useState(currentMonth);
  const [selected, setSelected] = useState('');
  const [state, setState] = useState<BreakState | ''>('OPEN');
  const [accepting, setAccepting] = useState(false);
  const periodOk = periodPattern.test(period.trim());
  const month = periodOk ? period.trim() : '';
  const detail = useReconDetail(month, selected);
  const breaks = useReconBreaks({ period: month, definition: selected, state }, periodOk);
  const run = useRunRecon();

  const definitions = detail.data?.definitions ?? [];
  const openTotal = definitions.reduce((sum, d) => sum + d.openBreaks, 0);
  const acceptedTotal = definitions.reduce((sum, d) => sum + d.acceptedBreaks, 0);
  const current = definitions.find((d) => d.code === selected);

  const runNow = (definition?: string) => {
    const body = { period: month, ...(definition ? { definition } : {}) };
    run.mutate(
      { body, key: keyFor(body) },
      {
        onSuccess: () => {
          release();
          announce(t('recon.run.done', { period: month }));
        },
      },
    );
  };

  const definitionColumns = useMemo<DataColumn<ReconDefinition>[]>(
    () => [
      identifierColumn<ReconDefinition>('code', t('recon.definition'), (d) => d.code, {
        size: 190,
      }),
      textColumn<ReconDefinition>('description', t('recon.description'), (d) => d.description),
      textColumn<ReconDefinition>('source', t('recon.source'), (d) => d.sourceModule, {
        size: 100,
      }),
      statusColumn<ReconDefinition>(
        'latest',
        t('recon.latestRun'),
        (d) => d.latestRun?.state ?? 'NONE',
        (d) =>
          d.latestRun ? (
            <RunStatePill state={d.latestRun.state} />
          ) : (
            <span className={styles.muted}>{t('recon.neverRun')}</span>
          ),
        { size: 150 },
      ),
      textColumn<ReconDefinition>('open', t('recon.openBreaks'), (d) => String(d.openBreaks), {
        size: 110,
      }),
      textColumn<ReconDefinition>(
        'accepted',
        t('recon.acceptedBreaks'),
        (d) => String(d.acceptedBreaks),
        { size: 120 },
      ),
    ],
    [t],
  );

  const breakColumns = useMemo<DataColumn<ReconBreak>[]>(
    () => [
      identifierColumn<ReconBreak>('definition', t('recon.definition'), (b) => b.definition, {
        size: 190,
      }),
      textColumn<ReconBreak>('kind', t('recon.kindLabel'), (b) => t(`recon.kind.${b.kind}`), {
        size: 170,
      }),
      statusColumn<ReconBreak>(
        'state',
        t('recon.stateLabel'),
        (b) => b.state,
        (b) => <BreakStatePill state={b.state} />,
        { size: 130 },
      ),
      rowMoneyColumn<ReconBreak>(
        'source',
        t('recon.sourceAmount'),
        (b) => b.sourceAmount,
        (b) => b.currency,
      ),
      rowMoneyColumn<ReconBreak>(
        'ledger',
        t('recon.ledgerAmount'),
        (b) => b.ledgerAmount,
        (b) => b.currency,
      ),
      rowMoneyColumn<ReconBreak>(
        'difference',
        t('recon.difference'),
        (b) => b.difference,
        (b) => b.currency,
        { adverse: (b) => isDifference(b.difference) },
      ),
    ],
    [t],
  );

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        title={t('recon.title')}
        overline={t('overline')}
        description={t('recon.lead')}
        actions={
          <LinkButton variant="secondary" to="/finance">
            {t('ops.back')}
          </LinkButton>
        }
      />
      <Section title={t('recon.periodSection')} family="brand">
        <div className={styles.stack}>
          <div className={styles.row}>
            <TextField
              label={t('recon.period')}
              helperText={t('recon.periodHelp')}
              mono
              value={period}
              onChange={setPeriod}
              errorMessage={periodOk ? undefined : t('recon.periodInvalid')}
            />
          </div>
          {run.isError ? <ProblemBanner error={run.error} title={t('recon.run.failed')} /> : null}
          <div className={styles.actions}>
            <Button
              variant="primary"
              isDisabled={!periodOk}
              isLoading={run.isPending}
              onPress={() => {
                runNow();
              }}
            >
              {t('recon.run.all')}
            </Button>
            <Button
              variant="secondary"
              isDisabled={!periodOk || openTotal === 0}
              onPress={() => {
                setAccepting(true);
              }}
            >
              {t('recon.accept.open')}
            </Button>
            <LinkButton variant="secondary" to="/finance/period-close">
              {t('recon.toClose')}
            </LinkButton>
          </div>
          {periodOk && detail.data ? (
            openTotal > 0 ? (
              <Banner
                variant="warning"
                live="none"
                title={t('recon.openBanner.title', { count: openTotal })}
              >
                {t('recon.openBanner.body')}
              </Banner>
            ) : (
              <Banner variant="success" live="none" title={t('recon.cleanBanner.title')}>
                {t('recon.cleanBanner.body', { accepted: acceptedTotal })}
              </Banner>
            )
          ) : null}
        </div>
      </Section>
      <Section title={t('recon.definitions')} family="teal" count={definitions.length}>
        {periodOk ? (
          <QueryView query={detail}>
            {(data) =>
              data.definitions.length === 0 ? (
                <EmptyState
                  kind="first-use"
                  illustration={<></>}
                  headingLevel={3}
                  headline={t('recon.emptyDefinitionsTitle')}
                  description={t('recon.emptyDefinitionsBody')}
                />
              ) : (
                <div className={styles.stack}>
                  <p className={styles.muted}>{t('recon.definitionsHelp')}</p>
                  <SimpleTable<ReconDefinition>
                    aria-label={t('recon.definitions')}
                    columns={definitionColumns}
                    data={data.definitions}
                    getRowId={(d) => d.code}
                    getRowLabel={(d) => d.code}
                    onOpen={(d) => {
                      setSelected((s) => (s === d.code ? '' : d.code));
                    }}
                  />
                </div>
              )
            }
          </QueryView>
        ) : (
          <p className={styles.muted}>{t('recon.periodInvalid')}</p>
        )}
      </Section>
      {current ? (
        <Section title={t('recon.selectedTitle', { definition: current.code })} family="info">
          <div className={styles.stack}>
            <p className={styles.muted}>
              {t('recon.selectedLead', {
                source: current.sourceModule,
                accounts: current.ledgerAccounts.join(', '),
              })}
            </p>
            {current.latestRun ? (
              <CurrencyTable run={current.latestRun} />
            ) : (
              <p>{t('recon.neverRun')}</p>
            )}
            {detail.data && detail.data.runs.length > 0 ? (
              <RunHistory runs={detail.data.runs} />
            ) : null}
            <div className={styles.actions}>
              <Button
                variant="secondary"
                isLoading={run.isPending}
                onPress={() => {
                  runNow(current.code);
                }}
              >
                {t('recon.run.one', { definition: current.code })}
              </Button>
              <Button
                variant="secondary"
                onPress={() => {
                  setSelected('');
                }}
              >
                {t('recon.clearSelection')}
              </Button>
            </div>
          </div>
        </Section>
      ) : null}
      <Section title={t('recon.breaks')} family="plum" count={breaks.data?.items.length}>
        <div className={styles.stack}>
          <div className={styles.row}>
            <Select
              label={t('recon.stateLabel')}
              value={state === '' ? 'ALL' : state}
              onChange={(v) => {
                setState(v && v !== 'ALL' ? (v as BreakState) : '');
              }}
              options={[
                { id: 'ALL', label: t('recon.allStates') },
                ...states.map((s) => ({ id: s, label: t(`recon.breakState.${s}`) })),
              ]}
            />
          </div>
          {periodOk ? (
            <QueryView query={breaks}>
              {(page) =>
                page.items.length === 0 ? (
                  <EmptyState
                    kind="first-use"
                    illustration={<></>}
                    headingLevel={3}
                    headline={t('recon.emptyBreaksTitle')}
                    description={t('recon.emptyBreaksBody')}
                  />
                ) : (
                  <SimpleTable<ReconBreak>
                    aria-label={t('recon.breaks')}
                    columns={breakColumns}
                    data={page.items}
                    getRowId={(b) => b.breakId}
                    getRowLabel={(b) => `${b.definition} ${b.currency}`}
                    onOpen={(b) => {
                      void navigate(
                        `/finance/reconciliation/breaks/${encodeURIComponent(b.breakId)}?period=${encodeURIComponent(b.period)}`,
                      );
                    }}
                  />
                )
              }
            </QueryView>
          ) : null}
        </div>
      </Section>
      {accepting ? (
        <AcceptBreaksDialog
          period={month}
          openBreaks={openTotal}
          onClose={() => {
            setAccepting(false);
          }}
          onDone={() => {
            setAccepting(false);
          }}
        />
      ) : null}
    </div>
  );
}
