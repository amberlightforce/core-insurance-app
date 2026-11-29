import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  EmptyState,
  LoadingState,
  StatusPill,
  TextField,
  announce,
  identifierColumn,
  statusColumn,
  textColumn,
  toast,
  type DataColumn,
} from '../../../design-system';
import { PageHeader, Section } from '../../staff/PageHeader';
import { problemOf } from '../../staff/problem';
import { SimpleTable } from '../../staff/SimpleTable';
import staff from '../../staff/staff.module.css';
import { useMigrationCaller } from '../access';
import { CommandDialog } from '../CommandDialog';
import styles from '../Migration.module.css';
import { MigrationSubnav } from '../MigrationSubnav';
import { ProblemBanner } from '../ProblemBanner';
import { parseTotals, scopeOf } from './totals';
import {
  useReconCommand,
  useReconResults,
  useSignoffStatus,
  type ReconCommand,
  type ReconResult,
} from './api';

const keyOf = (r: ReconResult) => `${r.module}/${r.objectType}/${r.key}/${r.currency}`;
const sample =
  '[{ "module": "BIL", "objectType": "Receivable", "currency": "EUR", "count": 120, "amount": "48250.40" }]';

type Semantic = 'success' | 'warning' | 'error' | 'disabled' | 'info';
const statusSemantic: Record<string, Semantic> = {
  MATCH: 'success',
  VARIANCE: 'error',
  MISSING_CORE: 'warning',
  MISSING_LEGACY: 'warning',
};

type Dialogs = { kind: 'run' } | { kind: 'load' } | { kind: 'waive'; keys: string[] } | null;

/** Reconciliation: legacy control totals against the core per object type and currency, with the variances waived in place. */
export function ReconciliationPage() {
  const { t } = useTranslation('migration');
  const [params, setParams] = useSearchParams();
  const scope = scopeOf(params.get('scope'));
  const [scopeInput, setScopeInput] = useState(scope);
  const { canWork, canSign } = useMigrationCaller();
  const results = useReconResults(scope);
  const signoff = useSignoffStatus(scope);
  const run = useReconCommand(scope);
  const { keyFor, release } = useIdempotencyKey();
  const [dialog, setDialog] = useState<Dialogs>(null);
  const [totalsText, setTotalsText] = useState('');
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);

  const waived = useMemo(() => new Set(signoff.data?.waivedVariances ?? []), [signoff.data]);
  const report = results.data;
  const noRun = results.isError && problemOf(results.error).status === 404;
  const open = report
    ? report.results.filter((r) => r.status !== 'MATCH' && !waived.has(keyOf(r)))
    : [];

  const send = (command: ReconCommand, done: string) => {
    run.mutate(
      { command, key: keyFor(command) },
      {
        onSuccess: () => {
          release();
          setDialog(null);
          setReason('');
          setTried(false);
          announce(t(done));
          toast.success({ title: t(done), description: scope });
        },
      },
    );
  };
  const openDialog = (next: Dialogs) => {
    run.reset();
    setTried(false);
    setReason('');
    setDialog(next);
  };

  const columns = useMemo<DataColumn<ReconResult>[]>(
    () => [
      identifierColumn<ReconResult>('module', t('recon.columns.module'), (r) => r.module, {
        size: 80,
      }),
      textColumn<ReconResult>('type', t('recon.columns.object'), (r) => r.objectType, {
        size: 150,
      }),
      textColumn<ReconResult>('key', t('recon.columns.key'), (r) => r.key || '—', { size: 130 }),
      textColumn<ReconResult>('ccy', t('recon.columns.currency'), (r) => r.currency, { size: 80 }),
      textColumn<ReconResult>(
        'count',
        t('recon.columns.count'),
        (r) => `${String(r.legacyCount)} / ${String(r.coreCount)}`,
        { size: 120 },
      ),
      textColumn<ReconResult>(
        'amount',
        t('recon.columns.amount'),
        (r) => `${r.legacyAmount} / ${r.coreAmount}`,
        { size: 220 },
      ),
      textColumn<ReconResult>('variance', t('recon.columns.variance'), (r) => r.amountVariance, {
        size: 110,
      }),
      statusColumn<ReconResult>(
        'status',
        t('recon.columns.status'),
        (r) => r.status,
        (r) =>
          waived.has(keyOf(r)) ? (
            <StatusPill
              semantic="pending-approval"
              text={t('recon.waived')}
              announceChanges={false}
            />
          ) : (
            <StatusPill
              semantic={statusSemantic[r.status] ?? 'disabled'}
              text={t(`recon.status.${r.status}`, { defaultValue: r.status })}
              announceChanges={false}
            />
          ),
        { size: 150 },
      ),
      statusColumn<ReconResult>(
        'actions',
        t('recon.columns.actions'),
        () => '',
        (r) =>
          canSign && r.status !== 'MATCH' && !waived.has(keyOf(r)) ? (
            <Button
              variant="ghost"
              aria-label={t('recon.waiveFor', { key: keyOf(r) })}
              onPress={() => {
                openDialog({ kind: 'waive', keys: [keyOf(r)] });
              }}
            >
              {t('recon.waive')}
            </Button>
          ) : null,
        { size: 110 },
      ),
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [t, canSign, waived],
  );

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('recon.title')}
        description={t('recon.lead')}
      />
      <MigrationSubnav current="reconciliation" />
      <Section title={t('recon.scopeTitle')}>
        <form
          className={styles.inline}
          noValidate
          onSubmit={(event) => {
            event.preventDefault();
            const next = scopeInput.trim();
            if (next) setParams({ scope: next });
          }}
        >
          <TextField
            label={t('recon.scope')}
            value={scopeInput}
            onChange={setScopeInput}
            helperText={t('recon.scopeHelp')}
          />
          <Button type="submit" variant="secondary">
            {t('recon.show')}
          </Button>
        </form>
        {canWork ? (
          <div className={styles.actions}>
            <Button
              variant="secondary"
              onPress={() => {
                setTotalsText('');
                openDialog({ kind: 'load' });
              }}
            >
              {t('recon.load')}
            </Button>
            <Button
              variant="commit"
              onPress={() => {
                openDialog({ kind: 'run' });
              }}
            >
              {t('recon.run')}
            </Button>
          </div>
        ) : (
          <Banner variant="info" live="none" title={t('recon.readOnly')}>
            {t('recon.readOnlyHelp')}
          </Banner>
        )}
      </Section>

      <Section
        title={t('recon.reportTitle')}
        {...(report ? { count: report.results.length } : {})}
        meta={
          report ? (
            <StatusPill
              semantic={report.green ? 'success' : open.length > 0 ? 'error' : 'warning'}
              text={t(
                report.green ? 'recon.green' : open.length > 0 ? 'recon.red' : 'recon.allWaived',
              )}
            />
          ) : undefined
        }
      >
        {results.isPending ? <LoadingState immediate>{t('recon.loading')}</LoadingState> : null}
        {noRun ? (
          <EmptyState kind="first-use" headingLevel={3} headline={t('recon.noRun', { scope })} />
        ) : null}
        {results.isError && !noRun ? <ProblemBanner error={results.error} /> : null}
        {report ? (
          <div className={styles.stack}>
            <ul className={styles.counts} aria-label={t('recon.summary')}>
              <li>
                <StatusPill semantic="success" text={t('recon.matched')} announceChanges={false} />{' '}
                <strong>{report.matched}</strong>
              </li>
              <li>
                <StatusPill semantic="error" text={t('recon.variances')} announceChanges={false} />{' '}
                <strong>{report.varianceCount}</strong>
              </li>
              <li>
                <StatusPill
                  semantic="pending-approval"
                  text={t('recon.waived')}
                  announceChanges={false}
                />{' '}
                <strong>{report.variances.filter((v) => waived.has(v)).length}</strong>
              </li>
            </ul>
            <p className="ds-caption">
              {t('recon.runInfo', {
                at: new Date(report.runAt).toLocaleString(),
                id: report.runId,
              })}
            </p>
            {canSign && open.length > 0 ? (
              <div className={styles.actions}>
                <Button
                  variant="secondary"
                  onPress={() => {
                    openDialog({ kind: 'waive', keys: open.map(keyOf) });
                  }}
                >
                  {t('recon.waiveAll', { count: open.length })}
                </Button>
              </div>
            ) : null}
            <div className={styles.scroll}>
              <SimpleTable<ReconResult>
                aria-label={t('recon.reportTitle')}
                columns={columns}
                data={report.results}
                getRowId={keyOf}
                getRowLabel={keyOf}
                emptyState={
                  <EmptyState kind="first-use" headingLevel={3} headline={t('recon.empty')} />
                }
              />
            </div>
          </div>
        ) : null}
      </Section>

      {dialog?.kind === 'run' ? (
        <CommandDialog
          title={t('recon.runTitle')}
          lead={t('recon.runLead', { scope })}
          submitLabel={t('recon.runSubmit')}
          isBusy={run.isPending}
          error={run.error}
          onClose={() => {
            setDialog(null);
          }}
          onSubmit={() => {
            send({ action: 'run', body: { scope } }, 'recon.done.run');
          }}
        />
      ) : null}

      {dialog?.kind === 'load' ? (
        <CommandDialog
          title={t('recon.loadTitle')}
          lead={t('recon.loadLead', { scope })}
          submitLabel={t('recon.loadSubmit')}
          isBusy={run.isPending}
          error={run.error}
          onClose={() => {
            setDialog(null);
          }}
          onSubmit={() => {
            setTried(true);
            const totals = parseTotals(totalsText);
            if (!totals) return;
            send({ action: 'load', body: { scope, totals } }, 'recon.done.load');
          }}
        >
          <TextField
            label={t('recon.totals')}
            multiline
            minRows={5}
            value={totalsText}
            onChange={setTotalsText}
            helperText={t('recon.totalsHelp', { sample })}
            errorMessage={tried && !parseTotals(totalsText) ? t('recon.totalsInvalid') : undefined}
          />
        </CommandDialog>
      ) : null}

      {dialog?.kind === 'waive' && report ? (
        <CommandDialog
          title={t('recon.waiveTitle')}
          lead={t('recon.waiveLead', { count: dialog.keys.length })}
          submitLabel={t('recon.waiveSubmit')}
          tone="warning"
          isBusy={run.isPending}
          error={run.error}
          onClose={() => {
            setDialog(null);
          }}
          onSubmit={() => {
            setTried(true);
            if (!reason.trim()) return;
            send(
              {
                action: 'waive',
                body: { runId: report.runId, varianceKeys: dialog.keys, reason: reason.trim() },
              },
              'recon.done.waive',
            );
          }}
        >
          <ul className={styles.stack}>
            {dialog.keys.slice(0, 6).map((k) => (
              <li key={k} className="ds-mono ds-caption">
                {k}
              </li>
            ))}
            {dialog.keys.length > 6 ? (
              <li className="ds-caption">{t('recon.more', { count: dialog.keys.length - 6 })}</li>
            ) : null}
          </ul>
          <TextField
            label={t('recon.reason')}
            multiline
            minRows={2}
            value={reason}
            onChange={setReason}
            helperText={t('recon.reasonHelp')}
            errorMessage={tried && !reason.trim() ? t('recon.reasonRequired') : undefined}
          />
        </CommandDialog>
      ) : null}
    </div>
  );
}
