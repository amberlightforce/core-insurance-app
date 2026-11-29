import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Banner, Button, StatusPill, TextField, announce, toast } from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import staff from '../../staff/staff.module.css';
import { useMigrationCaller } from '../access';
import { CommandDialog } from '../CommandDialog';
import styles from '../Migration.module.css';
import { blockerText } from '../blockers';
import { MigrationSubnav } from '../MigrationSubnav';
import { ProblemBanner } from '../ProblemBanner';
import {
  rememberPlan,
  useCutoverCommand,
  useCutoverPlan,
  type CutoverCommand,
  type CutoverPlan,
  type CutoverRollbackOutcome,
  type CutoverStep,
} from './api';
import { formatDuration } from './format';

type Semantic = 'disabled' | 'pending-approval' | 'info' | 'success' | 'warning' | 'error';
const stepSemantic: Record<string, Semantic> = {
  PENDING: 'disabled',
  IN_PROGRESS: 'info',
  DONE: 'success',
  ROLLED_BACK: 'warning',
};
const planSemantic: Record<string, Semantic> = {
  PLANNED: 'disabled',
  IN_PROGRESS: 'info',
  COMPLETED: 'success',
  ROLLED_BACK: 'warning',
  ROLLBACK_BLOCKED: 'error',
};

type Dialogs =
  { kind: 'complete'; step: CutoverStep } | { kind: 'dry-run' } | { kind: 'rollback' } | null;

/** Cut-over plan: the step board with timings, the go/no-go result and the rollback (dry run first, then a confirmed run). */
export function CutoverPage() {
  const { t } = useTranslation('migration');
  const { planId = '' } = useParams();
  const query = useCutoverPlan(planId);
  const plan = query.data;
  const planName = plan?.name;
  const planKind = plan?.kind;

  useEffect(() => {
    if (planName && planKind) rememberPlan({ planId, name: planName, kind: planKind });
  }, [planId, planName, planKind]);

  return (
    <div className={staff.page}>
      <QueryView query={query} notFoundMessage={t('cutover.notFound')}>
        {(p) => <CutoverBody plan={p} />}
      </QueryView>
      {query.isPending || query.isError ? <MigrationSubnav current="cutover" /> : null}
    </div>
  );
}

function CutoverBody({ plan }: { plan: CutoverPlan }) {
  const { t } = useTranslation('migration');
  const { canWork } = useMigrationCaller();
  const { keyFor, release } = useIdempotencyKey();
  const run = useCutoverCommand(plan.planId);
  const [dialog, setDialog] = useState<Dialogs>(null);
  const [note, setNote] = useState('');
  const [outcomes, setOutcomes] = useState<CutoverRollbackOutcome[]>([]);
  const [outcomesAreDryRun, setOutcomesAreDryRun] = useState(false);

  const finished = plan.status === 'ROLLED_BACK' || plan.status === 'COMPLETED';
  const closedForSteps =
    plan.status === 'ROLLED_BACK' ||
    plan.status === 'ROLLBACK_BLOCKED' ||
    plan.status === 'COMPLETED';
  const running = plan.steps.some((s) => s.status === 'IN_PROGRESS');
  const ranBatch = plan.steps.some(
    (s) => s.kind === 'BATCH_RUN' && (s.status === 'DONE' || s.status === 'IN_PROGRESS'),
  );
  const previewed = plan.rollbackPreviewedAt != null;
  const goStep = plan.steps.find((s) => s.kind === 'GO_NO_GO');

  const canStart = (s: CutoverStep) =>
    canWork &&
    !closedForSteps &&
    !running &&
    s.status === 'PENDING' &&
    plan.steps.every((x) => x.seq >= s.seq || x.status === 'DONE');

  const send = (command: CutoverCommand, done: string) => {
    run.mutate(
      { command, key: keyFor(command) },
      {
        onSuccess: (updated) => {
          release();
          setDialog(null);
          setNote('');
          if (command.action === 'rollback') {
            setOutcomes(updated.rollback);
            setOutcomesAreDryRun(command.body.dryRun);
          }
          announce(t(done));
          toast.success({ title: t(done), description: plan.name });
        },
      },
    );
  };
  const open = (next: Dialogs) => {
    run.reset();
    setNote('');
    setDialog(next);
  };

  return (
    <>
      <PageHeader
        overline={t('overline')}
        title={plan.name}
        recordId={plan.planId}
        subtitle={
          <>
            <StatusPill
              semantic={planSemantic[plan.status] ?? 'disabled'}
              text={t(`cutover.status.${plan.status}`, { defaultValue: plan.status })}
            />
            <StatusPill
              semantic={plan.kind === 'CUTOVER' ? 'warning' : 'info'}
              text={t(`cutover.kind.${plan.kind}`, { defaultValue: plan.kind })}
              announceChanges={false}
            />
          </>
        }
        actions={
          <LinkButton variant="secondary" to="/admin/migration/cutover">
            {t('cutover.back')}
          </LinkButton>
        }
        facts={[
          { id: 'scope', label: t('cutover.scope'), value: plan.scope },
          { id: 'total', label: t('cutover.total'), value: formatDuration(plan.totalDurationMs) },
          { id: 'by', label: t('waves.createdBy'), value: plan.createdBy },
        ]}
      />
      <MigrationSubnav current="cutover" />

      {plan.kind === 'REHEARSAL' ? (
        <Banner variant="info" live="none" title={t('cutover.rehearsalTitle')}>
          {t('cutover.rehearsalHelp')}
        </Banner>
      ) : null}

      <Section
        title={t('cutover.goTitle')}
        meta={
          goStep?.result ? (
            <StatusPill
              semantic={goStep.result === 'GO' ? 'success' : 'error'}
              text={t(`cutover.result.${goStep.result}`, { defaultValue: goStep.result })}
            />
          ) : (
            <StatusPill
              semantic="disabled"
              text={t('cutover.notChecked')}
              announceChanges={false}
            />
          )
        }
      >
        <p className="ds-caption">{t('cutover.goHelp')}</p>
        {goStep?.result === 'NO_GO' && goStep.note ? (
          <Banner variant="warning" live="none" title={t('cutover.noGoTitle')}>
            <ul className={styles.stack}>
              {goStep.note
                .split(' | ')[0]
                ?.split(', ')
                .map((b) => (
                  <li key={b}>{blockerText(t, b)}</li>
                ))}
            </ul>
          </Banner>
        ) : null}
        <div className={styles.actions}>
          <LinkButton
            variant="secondary"
            to={`/admin/migration/signoff?scope=${encodeURIComponent(plan.scope)}`}
          >
            {t('cutover.toSignoff')}
          </LinkButton>
          <LinkButton
            variant="secondary"
            to={`/admin/migration/reconciliation?scope=${encodeURIComponent(plan.scope)}`}
          >
            {t('signoff.toRecon')}
          </LinkButton>
        </div>
      </Section>

      <Section title={t('cutover.stepsTitle')} count={plan.steps.length}>
        <ol className={styles.board} aria-label={t('cutover.stepsTitle')}>
          {plan.steps.map((s) => (
            <li key={s.seq} className={styles.step} data-status={s.status}>
              <div className={styles.stepHead}>
                <span className={styles.stepNo} aria-hidden="true">
                  {s.seq}
                </span>
                <strong>{t(`cutover.stepKind.${s.kind}`, { defaultValue: s.kind })}</strong>
                <StatusPill
                  semantic={stepSemantic[s.status] ?? 'disabled'}
                  text={t(`cutover.stepStatus.${s.status}`, { defaultValue: s.status })}
                  announceChanges={false}
                />
              </div>
              {s.batchId ? (
                <div className={styles.linkWrap}>
                  <LinkButton to={`/admin/migration/batches/${s.batchId}`}>
                    <span className="ds-mono">{s.batchId.slice(0, 8)}</span>
                  </LinkButton>
                </div>
              ) : null}
              <dl className={styles.timing}>
                <div>
                  <dt>{t('cutover.started')}</dt>
                  <dd>{s.startedAt ? new Date(s.startedAt).toLocaleTimeString() : '—'}</dd>
                </div>
                <div>
                  <dt>{t('cutover.duration')}</dt>
                  <dd>{formatDuration(s.durationMs)}</dd>
                </div>
              </dl>
              {s.result ? (
                <span className="ds-caption">
                  {t('cutover.resultLabel')}:{' '}
                  {t(`cutover.result.${s.result}`, { defaultValue: s.result })}
                </span>
              ) : null}
              {s.note && s.result !== 'NO_GO' ? <span className="ds-caption">{s.note}</span> : null}
              {canWork ? (
                <div className={styles.actions}>
                  {canStart(s) ? (
                    <Button
                      variant="secondary"
                      onPress={() => {
                        send(
                          { action: 'start-step', body: { planId: plan.planId, seq: s.seq } },
                          'cutover.done.start',
                        );
                      }}
                    >
                      {t('cutover.start')}
                    </Button>
                  ) : null}
                  {s.status === 'IN_PROGRESS' ? (
                    <Button
                      variant="commit"
                      onPress={() => {
                        open({ kind: 'complete', step: s });
                      }}
                    >
                      {t('cutover.complete')}
                    </Button>
                  ) : null}
                </div>
              ) : null}
            </li>
          ))}
        </ol>
        {run.isError && dialog === null ? <ProblemBanner error={run.error} /> : null}
      </Section>

      <Section
        title={t('cutover.rollbackTitle')}
        meta={
          plan.status === 'ROLLED_BACK' ? (
            <StatusPill semantic="warning" text={t('cutover.status.ROLLED_BACK')} />
          ) : previewed ? (
            <StatusPill semantic="info" text={t('cutover.previewed')} announceChanges={false} />
          ) : undefined
        }
      >
        <div className={styles.stack}>
          <p className="ds-caption">{t('cutover.rollbackHelp')}</p>
          {plan.status === 'ROLLBACK_BLOCKED' ? (
            <Banner variant="danger" live="none" title={t('cutover.blockedTitle')}>
              {t('cutover.blockedHelp')}
            </Banner>
          ) : null}
          {canWork && ranBatch && plan.status !== 'ROLLED_BACK' ? (
            <div className={styles.actions}>
              <Button
                variant="secondary"
                onPress={() => {
                  open({ kind: 'dry-run' });
                }}
              >
                {t('cutover.dryRun')}
              </Button>
              <Button
                variant="danger"
                isDisabled={!previewed}
                onPress={() => {
                  open({ kind: 'rollback' });
                }}
              >
                {t('cutover.rollback')}
              </Button>
            </div>
          ) : null}
          {canWork && ranBatch && !previewed && !finished ? (
            <p className="ds-caption">{t('cutover.dryRunFirst')}</p>
          ) : null}
          {outcomes.length > 0 ? (
            <div className={styles.stack}>
              <strong>
                {t(outcomesAreDryRun ? 'cutover.previewTitle' : 'cutover.outcomesTitle')}
              </strong>
              <ul className={styles.timeline} aria-label={t('cutover.outcomesTitle')}>
                {outcomes.map((o) => (
                  <li key={o.batchId}>
                    <span className="ds-mono">{o.batchId.slice(0, 8)}</span>
                    <span className="ds-caption">{o.status}</span>
                    <span className="ds-caption">
                      {t('cutover.outcome', {
                        reversed: o.reversed,
                        blocked: o.blocked,
                        routing: o.routingRestored,
                      })}
                    </span>
                  </li>
                ))}
              </ul>
            </div>
          ) : null}
        </div>
      </Section>

      {dialog?.kind === 'complete' ? (
        <CommandDialog
          title={t('cutover.completeTitle', { seq: dialog.step.seq })}
          lead={t(
            dialog.step.kind === 'GO_NO_GO' ? 'cutover.completeGoLead' : 'cutover.completeLead',
          )}
          submitLabel={t('cutover.completeSubmit')}
          isBusy={run.isPending}
          error={run.error}
          onClose={() => {
            setDialog(null);
          }}
          onSubmit={() => {
            send(
              {
                action: 'complete-step',
                body: {
                  planId: plan.planId,
                  seq: dialog.step.seq,
                  ...(note.trim() ? { note: note.trim() } : {}),
                },
              },
              'cutover.done.complete',
            );
          }}
        >
          <TextField
            label={t('cutover.note')}
            multiline
            minRows={2}
            value={note}
            onChange={setNote}
          />
        </CommandDialog>
      ) : null}

      {dialog?.kind === 'dry-run' ? (
        <CommandDialog
          title={t('cutover.dryRunTitle')}
          lead={t('cutover.dryRunLead')}
          submitLabel={t('cutover.dryRunSubmit')}
          isBusy={run.isPending}
          error={run.error}
          onClose={() => {
            setDialog(null);
          }}
          onSubmit={() => {
            send(
              { action: 'rollback', body: { planId: plan.planId, dryRun: true } },
              'cutover.done.dryRun',
            );
          }}
        />
      ) : null}

      {dialog?.kind === 'rollback' ? (
        <CommandDialog
          title={t('cutover.rollbackConfirmTitle', { name: plan.name })}
          lead={t('cutover.rollbackConfirmLead')}
          submitLabel={t('cutover.rollbackSubmit')}
          tone="danger"
          isBusy={run.isPending}
          error={run.error}
          onClose={() => {
            setDialog(null);
          }}
          onSubmit={() => {
            send(
              { action: 'rollback', body: { planId: plan.planId, dryRun: false } },
              'cutover.done.rollback',
            );
          }}
        />
      ) : null}
    </>
  );
}
