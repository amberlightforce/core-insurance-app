import { useState } from 'react';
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
  toast,
} from '../../../design-system';
import { useDevSession } from '../../../dev-auth/devAuth';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { problemOf } from '../../staff/problem';
import staff from '../../staff/staff.module.css';
import { useMigrationCaller } from '../access';
import { CommandDialog } from '../CommandDialog';
import styles from '../Migration.module.css';
import { blockerText } from '../blockers';
import { MigrationSubnav } from '../MigrationSubnav';
import { ProblemBanner } from '../ProblemBanner';
import {
  signatories,
  useSignoffCommand,
  useSignoffStatus,
  type Signatory,
  type SignoffCommand,
  type SignoffSignatory,
} from './api';
import { scopeOf } from './totals';

/** The dev role that holds each signatory seat (permission grants MIG.WAVE_SIGNOFF); the server enforces it. */
const seatRole: Record<Signatory, string> = {
  FINANCE_CONTROLLER: 'Staff.Finance',
  COMPLIANCE_OFFICER: 'Staff.ComplianceOfficer',
  MIGRATION_LEAD: 'Staff.MigrationManager',
};

type Semantic = 'pending-approval' | 'success' | 'error';
const seatSemantic: Record<string, Semantic> = {
  PENDING: 'pending-approval',
  APPROVED: 'success',
  REJECTED: 'error',
};

type Dialogs =
  { kind: 'request' } | { kind: 'decide'; decision: 'approve' | 'reject'; seat: Signatory } | null;

/** Wave sign-off: three signatories, the blockers that keep a wave open, and maker ≠ checker refusals shown in place. */
export function SignoffPage() {
  const { t } = useTranslation('migration');
  const [params, setParams] = useSearchParams();
  const scope = scopeOf(params.get('scope'));
  const [scopeInput, setScopeInput] = useState(scope);
  const { canWork } = useMigrationCaller();
  const roles = useDevSession()?.user.roles ?? [];
  const status = useSignoffStatus(scope);
  const run = useSignoffCommand(scope);
  const { keyFor, release } = useIdempotencyKey();
  const [dialog, setDialog] = useState<Dialogs>(null);
  const [comment, setComment] = useState('');

  const data = status.data;
  const openCount = data ? data.variances.length - data.waivedVariances.length : 0;
  const queryProblem = status.isError ? problemOf(status.error) : null;

  const send = (command: SignoffCommand, done: string) => {
    run.mutate(
      { command, key: keyFor(command) },
      {
        onSuccess: () => {
          release();
          setDialog(null);
          setComment('');
          announce(t(done));
          toast.success({ title: t(done), description: scope });
        },
      },
    );
  };
  const open = (next: Dialogs) => {
    run.reset();
    setComment('');
    setDialog(next);
  };
  const seatOf = (s: Signatory): SignoffSignatory | undefined =>
    data?.signatories.find((x) => x.signatory === s);

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('signoff.title')}
        description={t('signoff.lead')}
      />
      <MigrationSubnav current="signoff" />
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
            helperText={t('signoff.scopeHelp')}
          />
          <Button type="submit" variant="secondary">
            {t('recon.show')}
          </Button>
        </form>
      </Section>

      {status.isPending ? <LoadingState immediate>{t('recon.loading')}</LoadingState> : null}
      {queryProblem ? <ProblemBanner error={status.error} /> : null}

      {data ? (
        <>
          <Section
            title={t('signoff.stateTitle')}
            meta={
              <StatusPill
                semantic={data.ready ? 'success' : 'warning'}
                text={t(data.ready ? 'signoff.ready' : 'signoff.blocked')}
              />
            }
          >
            <div className={styles.stack}>
              {data.ready ? (
                <Banner variant="success" live="none" title={t('signoff.readyTitle')}>
                  {t('signoff.readyHelp')}
                </Banner>
              ) : (
                <Banner variant="warning" live="none" title={t('signoff.blockedTitle')}>
                  <ul className={styles.stack}>
                    {data.blockers.map((b) => (
                      <li key={b}>{blockerText(t, b)}</li>
                    ))}
                  </ul>
                </Banner>
              )}
              <ul className={styles.counts} aria-label={t('signoff.stateTitle')}>
                <li>
                  <StatusPill
                    semantic={data.green ? 'success' : openCount > 0 ? 'error' : 'warning'}
                    text={t(
                      data.green ? 'recon.green' : openCount > 0 ? 'recon.red' : 'recon.allWaived',
                    )}
                    announceChanges={false}
                  />
                </li>
                <li>
                  <span className="ds-caption">
                    {t('signoff.varianceCounts', {
                      open: openCount,
                      waived: data.waivedVariances.length,
                    })}
                  </span>
                </li>
              </ul>
              <div className={styles.actions}>
                <LinkButton
                  variant="secondary"
                  to={`/admin/migration/reconciliation?scope=${encodeURIComponent(scope)}`}
                >
                  {t('signoff.toRecon')}
                </LinkButton>
                {canWork ? (
                  <Button
                    variant="commit"
                    onPress={() => {
                      open({ kind: 'request' });
                    }}
                  >
                    {t(data.signoffId ? 'signoff.requestAgain' : 'signoff.request')}
                  </Button>
                ) : null}
              </div>
              {data.requestedBy ? (
                <p className="ds-caption">{t('signoff.requestedBy', { who: data.requestedBy })}</p>
              ) : null}
            </div>
          </Section>

          <Section title={t('signoff.seatsTitle')} count={signatories.length}>
            {data.signoffId ? (
              <ul className={styles.seats} aria-label={t('signoff.seatsTitle')}>
                {signatories.map((s) => {
                  const seat = seatOf(s);
                  const pending = seat?.status === 'PENDING';
                  const mine = roles.includes(seatRole[s]);
                  return (
                    <li key={s} className={styles.seat}>
                      <strong>{t(`signoff.seat.${s}`)}</strong>
                      <StatusPill
                        semantic={seatSemantic[seat?.status ?? 'PENDING'] ?? 'pending-approval'}
                        text={t(`signoff.seatStatus.${seat?.status ?? 'PENDING'}`)}
                        announceChanges={false}
                      />
                      {seat?.decidedBy ? (
                        <span className="ds-caption">
                          {t('signoff.decidedBy', {
                            who: seat.decidedBy,
                            at: seat.decidedAt ? new Date(seat.decidedAt).toLocaleString() : '',
                          })}
                        </span>
                      ) : null}
                      {seat?.comment ? <span className="ds-caption">“{seat.comment}”</span> : null}
                      {pending && mine ? (
                        <div className={styles.actions}>
                          <Button
                            variant="commit"
                            aria-label={t('signoff.approveFor', { seat: t(`signoff.seat.${s}`) })}
                            onPress={() => {
                              open({ kind: 'decide', decision: 'approve', seat: s });
                            }}
                          >
                            {t('signoff.approve')}
                          </Button>
                          <Button
                            variant="secondary"
                            aria-label={t('signoff.rejectFor', { seat: t(`signoff.seat.${s}`) })}
                            onPress={() => {
                              open({ kind: 'decide', decision: 'reject', seat: s });
                            }}
                          >
                            {t('signoff.reject')}
                          </Button>
                        </div>
                      ) : null}
                    </li>
                  );
                })}
              </ul>
            ) : (
              <EmptyState kind="first-use" headingLevel={3} headline={t('signoff.noSignoff')} />
            )}
          </Section>
        </>
      ) : null}

      {dialog?.kind === 'request' ? (
        <CommandDialog
          title={t('signoff.requestTitle')}
          lead={t('signoff.requestLead', { scope })}
          submitLabel={t('signoff.requestSubmit')}
          isBusy={run.isPending}
          error={run.error}
          onClose={() => {
            setDialog(null);
          }}
          onSubmit={() => {
            send({ action: 'request', body: { scope } }, 'signoff.done.request');
          }}
        />
      ) : null}

      {dialog?.kind === 'decide' && data?.signoffId ? (
        <CommandDialog
          title={t(`signoff.${dialog.decision}Title`, { seat: t(`signoff.seat.${dialog.seat}`) })}
          lead={t(`signoff.${dialog.decision}Lead`)}
          submitLabel={t(`signoff.${dialog.decision}Submit`)}
          tone={dialog.decision === 'reject' ? 'danger' : 'brand'}
          isBusy={run.isPending}
          error={run.error}
          onClose={() => {
            setDialog(null);
          }}
          onSubmit={() => {
            send(
              {
                action: dialog.decision,
                body: {
                  signoffId: data.signoffId ?? '',
                  signatory: dialog.seat,
                  ...(comment.trim() ? { comment: comment.trim() } : {}),
                },
              },
              `signoff.done.${dialog.decision}`,
            );
          }}
        >
          <TextField
            label={t('signoff.comment')}
            multiline
            minRows={2}
            value={comment}
            onChange={setComment}
          />
        </CommandDialog>
      ) : null}
    </div>
  );
}
