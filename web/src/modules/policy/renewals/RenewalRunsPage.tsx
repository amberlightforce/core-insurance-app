import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  EmptyState,
  ProgressBar,
  Switch,
  TextField,
  actionsColumn,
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
import { useFormat } from '../../staff/useFormat';
import {
  usePauseRun,
  useRenewalRun,
  useRenewalRuns,
  useRetryItem,
  useStartRun,
  type RenewalRun,
  type RenewalRunItem,
} from './api';
import { handled, outcomes } from './model';
import { OutcomePill, RunStatusPill } from './parts';
import renewalStyles from './Renewals.module.css';

const shortId = (id: string) => id.slice(-8);

function StartForm({ onStarted }: { onStarted: (run: RenewalRun) => void }) {
  const { t } = useTranslation('policy');
  const { keyFor, release } = useIdempotencyKey();
  const start = useStartRun();
  const [windowDays, setWindowDays] = useState('');
  const [product, setProduct] = useState('');
  const [dryRun, setDryRun] = useState(true);
  const days = windowDays.trim() === '' ? undefined : Number(windowDays);
  const invalid = days !== undefined && (!Number.isInteger(days) || days < 1);
  const body = {
    ...(days !== undefined && !invalid ? { windowDays: days } : {}),
    ...(product.trim() ? { product: product.trim() } : {}),
    dryRun,
  };
  return (
    <div className={styles.stack}>
      <div className={renewalStyles.form}>
        <TextField
          label={t('renewals.start.window')}
          value={windowDays}
          onChange={setWindowDays}
          inputMode="numeric"
          helperText={t('renewals.start.windowHelp')}
          errorMessage={invalid ? t('renewals.start.windowInvalid') : undefined}
        />
        <TextField
          label={t('renewals.start.product')}
          value={product}
          onChange={setProduct}
          helperText={t('renewals.start.productHelp')}
        />
        <Switch isSelected={dryRun} onChange={setDryRun}>
          {t('renewals.start.dryRun')}
        </Switch>
      </div>
      <p className={renewalStyles.hint}>
        {t(dryRun ? 'renewals.start.dryRunOn' : 'renewals.start.dryRunOff')}
      </p>
      {start.isError ? (
        <ProblemBanner error={start.error} title={t('renewals.start.failed')} />
      ) : null}
      <div className={styles.actions}>
        <Button
          variant="primary"
          isLoading={start.isPending}
          isDisabled={invalid}
          onPress={() => {
            start.mutate(
              { body, key: keyFor(body) },
              {
                onSuccess: ({ run }) => {
                  release();
                  onStarted(run);
                },
              },
            );
          }}
        >
          {t(dryRun ? 'renewals.start.submitDry' : 'renewals.start.submit')}
        </Button>
      </div>
    </div>
  );
}

function Tiles({ run }: { run: RenewalRun }) {
  const { t } = useTranslation('policy');
  return (
    <ul className={renewalStyles.tiles} aria-label={t('renewals.run.counts')}>
      {outcomes.map((outcome) => {
        const count = run.counts[outcome] ?? 0;
        if (count === 0 && outcome !== 'FAILED' && outcome !== 'PENDING') return null;
        return (
          <li
            key={outcome}
            className={renewalStyles.tile}
            data-failed={outcome === 'FAILED' && count > 0 ? 'true' : 'false'}
          >
            <span className={renewalStyles.tileValue}>{count}</span>
            <span className={renewalStyles.tileLabel}>{t(`renewals.outcome.${outcome}`)}</span>
          </li>
        );
      })}
    </ul>
  );
}

function ItemsTable({
  run,
  onRetry,
  retrying,
}: {
  run: RenewalRun;
  onRetry: (item: RenewalRunItem) => void;
  retrying: string | null;
}) {
  const { t } = useTranslation('policy');
  const fmt = useFormat();
  const columns = useMemo<DataColumn<RenewalRunItem>[]>(
    () => [
      textColumn<RenewalRunItem>('seq', t('renewals.items.seq'), (i) => String(i.seq), {
        size: 70,
      }),
      identifierColumn<RenewalRunItem>('term', t('renewals.items.term'), (i) => shortId(i.termId), {
        size: 110,
      }),
      statusColumn<RenewalRunItem>(
        'outcome',
        t('renewals.items.outcome'),
        (i) => i.outcome,
        (i) => <OutcomePill outcome={i.outcome} />,
        { size: 200 },
      ),
      textColumn<RenewalRunItem>(
        'reason',
        t('renewals.items.reason'),
        (i) => [i.errorCode, i.detail].filter(Boolean).join(' · '),
        { size: 320 },
      ),
      textColumn<RenewalRunItem>(
        'attempts',
        t('renewals.items.attempts'),
        (i) => String(i.attempts),
        {
          size: 100,
        },
      ),
      textColumn<RenewalRunItem>(
        'updated',
        t('renewals.items.updated'),
        (i) => fmt.dateTime(i.updatedAt),
        { size: 170 },
      ),
      actionsColumn<RenewalRunItem>(
        t('renewals.items.actions'),
        (i) =>
          i.outcome === 'FAILED' ? (
            <Button
              variant="secondary"
              size="sm"
              isLoading={retrying === i.itemId}
              onPress={() => {
                onRetry(i);
              }}
            >
              {t('renewals.items.retry')}
            </Button>
          ) : null,
        { size: 110 },
      ),
    ],
    [t, fmt, retrying, onRetry],
  );
  return (
    <SimpleTable<RenewalRunItem>
      aria-label={t('renewals.items.title')}
      columns={columns}
      data={run.items}
      getRowId={(i) => i.itemId}
      getRowLabel={(i) => `${String(i.seq)} ${shortId(i.termId)}`}
    />
  );
}

function RunDetail({ runId }: { runId: string }) {
  const { t } = useTranslation('policy');
  const fmt = useFormat();
  const { keyFor, release } = useIdempotencyKey();
  const query = useRenewalRun(runId);
  const pause = usePauseRun();
  const resume = useStartRun();
  const retry = useRetryItem();
  const failure = pause.error ?? resume.error ?? retry.error;
  return (
    <QueryView query={query} notFoundMessage={t('renewals.run.notFound')}>
      {(run) => {
        const done = handled(run.counts, run.total);
        return (
          <div className={styles.stack}>
            <div className={renewalStyles.summary}>
              <RunStatusPill status={run.status} />
              {run.dryRun ? (
                <span className={renewalStyles.hint}>{t('renewals.run.dryRunTag')}</span>
              ) : null}
              <span className={renewalStyles.hint}>
                {t('renewals.run.scope', {
                  days: run.windowDays,
                  product: run.product ?? '',
                  hasProduct: run.product ? 'yes' : 'no',
                })}
              </span>
              <span className={renewalStyles.hint}>
                {t('renewals.run.started', { when: fmt.dateTime(run.createdAt) })}
              </span>
            </div>
            <ProgressBar
              label={t('renewals.run.progress')}
              value={done}
              maxValue={Math.max(run.total, 1)}
              showCount
            />
            <Tiles run={run} />
            {run.status === 'RUNNING' ? (
              <Banner variant="info" live="none" title={t('renewals.run.runningNote')} />
            ) : null}
            {run.status === 'PAUSED' ? (
              <Banner variant="warning" live="none" title={t('renewals.run.pausedNote')} />
            ) : null}
            {failure ? (
              <ProblemBanner error={failure} title={t('renewals.run.actionFailed')} />
            ) : null}
            <div className={styles.actions}>
              {run.status === 'RUNNING' ? (
                <Button
                  variant="secondary"
                  isLoading={pause.isPending}
                  onPress={() => {
                    const body = { runId: run.runId };
                    pause.mutate({ body, key: keyFor({ pause: body }) }, { onSuccess: release });
                  }}
                >
                  {t('renewals.run.pause')}
                </Button>
              ) : null}
              {run.status === 'PAUSED' ? (
                <Button
                  variant="primary"
                  isLoading={resume.isPending}
                  onPress={() => {
                    const body = { resumeRunId: run.runId };
                    resume.mutate({ body, key: keyFor({ resume: body }) }, { onSuccess: release });
                  }}
                >
                  {t('renewals.run.resume')}
                </Button>
              ) : null}
            </div>
            {run.items.length === 0 ? (
              <EmptyState
                kind="first-use"
                headingLevel={3}
                headline={t('renewals.items.emptyTitle')}
                description={t('renewals.items.emptyBody')}
              />
            ) : (
              <>
                {run.total > run.items.length ? (
                  <p className={renewalStyles.hint}>
                    {t('renewals.items.truncated', { shown: run.items.length, total: run.total })}
                  </p>
                ) : null}
                <ItemsTable
                  run={run}
                  retrying={retry.isPending ? (retry.variables.body.itemId ?? null) : null}
                  onRetry={(item) => {
                    const body = { runId: run.runId, itemId: item.itemId };
                    retry.mutate({ body, key: keyFor({ retry: body }) }, { onSuccess: release });
                  }}
                />
              </>
            )}
          </div>
        );
      }}
    </QueryView>
  );
}

/** BO-POL-14 (REQ-POL-247): start, watch, pause and resume the batch renewal run; retry failed items. */
export function RenewalRunsPage() {
  const { t } = useTranslation('policy');
  const fmt = useFormat();
  const [params, setParams] = useSearchParams();
  const runs = useRenewalRuns();
  const selected = params.get('run') ?? runs.data?.items[0]?.runId;
  const select = (runId: string) => {
    setParams({ run: runId }, { replace: true });
  };
  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        title={t('renewals.title')}
        overline={t('renewals.overline')}
        description={t('renewals.lead')}
        actions={
          <LinkButton variant="secondary" to="/policies">
            {t('renewals.back')}
          </LinkButton>
        }
      />
      <Section title={t('renewals.start.title')} family="brand">
        <StartForm
          onStarted={(run) => {
            select(run.runId);
          }}
        />
      </Section>
      <Section title={t('renewals.run.title')} family="info">
        {selected ? (
          <RunDetail key={selected} runId={selected} />
        ) : runs.isPending ? null : (
          <EmptyState
            kind="first-use"
            headingLevel={3}
            headline={t('renewals.run.noneTitle')}
            description={t('renewals.run.noneBody')}
          />
        )}
      </Section>
      <Section
        title={t('renewals.recent.title')}
        {...(runs.data ? { count: runs.data.items.length } : {})}
      >
        <QueryView query={runs}>
          {(list) =>
            list.items.length === 0 ? (
              <p className={renewalStyles.hint}>{t('renewals.recent.empty')}</p>
            ) : (
              <ul className={renewalStyles.runList} aria-label={t('renewals.recent.title')}>
                {list.items.map((run) => (
                  <li key={run.runId} className={renewalStyles.runRow}>
                    <span className={renewalStyles.runId}>{shortId(run.runId)}</span>
                    <RunStatusPill status={run.status} />
                    <span className={renewalStyles.runMeta}>
                      {t('renewals.recent.meta', {
                        when: fmt.dateTime(run.createdAt),
                        total: run.total,
                        failed: run.counts.FAILED ?? 0,
                        dry: run.dryRun ? 'yes' : 'no',
                      })}
                    </span>
                    <Button
                      variant="ghost"
                      size="sm"
                      onPress={() => {
                        select(run.runId);
                      }}
                    >
                      {t('renewals.recent.open')}
                    </Button>
                  </li>
                ))}
              </ul>
            )
          }
        </QueryView>
      </Section>
    </div>
  );
}
