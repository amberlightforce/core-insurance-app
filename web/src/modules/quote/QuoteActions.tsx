import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { Button, Dialog, Select, TextField, toast } from '../../design-system';
import { ProblemBanner } from '../staff/ProblemBanner';
import styles from '../staff/staff.module.css';
import quoteStyles from './Quotes.module.css';
import { useQuoteCommands } from './jobsApi';
import { allowedActions, notTakenReasons, type QuoteAction as Action } from './actionRules';

/** The facts the lifecycle commands need from a job (a list row or the job view). */
export interface QuoteActionTarget {
  jobId: string;
  jobNumber?: string | undefined;
  state: string;
  currentVersionNo: number;
  recordVersion?: number | undefined;
}

/**
 * Row actions of a quote job: new version, copy, requote, mark not taken. Each opens a small dialog that sends the
 * command with the job's record version (a stale version comes back as a problem in the dialog).
 */
export function QuoteActions({
  job,
  versionNo,
  size = 'sm',
}: {
  job: QuoteActionTarget;
  /** Version a copy applies to (default: the job's current version). */
  versionNo?: number;
  size?: 'sm' | 'md';
}) {
  const { t } = useTranslation('quote');
  const navigate = useNavigate();
  const commands = useQuoteCommands();
  const [open, setOpen] = useState<Action | null>(null);
  const [target, setTarget] = useState<'NEW_VERSION' | 'NEW_JOB'>('NEW_VERSION');
  const [artefact, setArtefact] = useState<'IN_FORCE_NOW' | 'PINNED'>('IN_FORCE_NOW');
  const [reason, setReason] = useState<string | null>(null);
  const [text, setText] = useState('');
  const [tried, setTried] = useState(false);
  const version = versionNo ?? job.currentVersionNo;
  const recordVersion = job.recordVersion;
  const label = job.jobNumber ?? job.jobId.slice(0, 8);

  const close = () => {
    setOpen(null);
    setTried(false);
    commands.newVersion.reset();
    commands.copyVersion.reset();
    commands.requote.reset();
    commands.notTaken.reset();
  };
  const finish = (key: string) => {
    toast.success({ title: t(`quotes.done.${key}`), description: label });
    close();
  };

  if (recordVersion === undefined) return null;

  const mutation = {
    newVersion: commands.newVersion,
    copy: commands.copyVersion,
    requote: commands.requote,
    notTaken: commands.notTaken,
  };
  const error = open ? mutation[open].error : null;
  const busy = open ? mutation[open].isPending : false;

  const submit = () => {
    if (open === 'newVersion') {
      commands.newVersion.mutate(
        { jobId: job.jobId, sourceVersion: version, expectedRecordVersion: recordVersion },
        {
          onSuccess: () => {
            finish('newVersion');
          },
        },
      );
    } else if (open === 'copy') {
      commands.copyVersion.mutate(
        { jobId: job.jobId, sourceVersion: version, target, expectedRecordVersion: recordVersion },
        {
          onSuccess: (r) => {
            finish('copy');
            if (target === 'NEW_JOB') void navigate(`/policies/quotes/${r.jobId}`);
          },
        },
      );
    } else if (open === 'requote') {
      commands.requote.mutate(
        {
          jobId: job.jobId,
          versionNo: job.currentVersionNo,
          expectedRecordVersion: recordVersion,
          ratingArtefact: artefact,
        },
        {
          onSuccess: () => {
            finish('requote');
          },
        },
      );
    } else if (open === 'notTaken') {
      setTried(true);
      if (!reason) return;
      commands.notTaken.mutate(
        {
          jobId: job.jobId,
          reasonCode: reason,
          expectedRecordVersion: recordVersion,
          ...(text.trim() ? { text: text.trim() } : {}),
        },
        {
          onSuccess: () => {
            finish('notTaken');
          },
        },
      );
    }
  };

  const actions = allowedActions(job.state);
  return (
    <>
      <div
        className={quoteStyles.actions}
        role="group"
        aria-label={t('quotes.actions.label', { number: label })}
      >
        {actions.map((a) => (
          <Button
            key={a}
            variant={a === 'newVersion' ? 'secondary' : 'ghost'}
            size={size}
            onPress={() => {
              setOpen(a);
            }}
          >
            {t(`quotes.actions.${a}`)}
          </Button>
        ))}
      </div>
      {open ? (
        <Dialog
          isOpen
          title={t(`quotes.dialog.${open}.title`, { number: label })}
          size="md"
          tone={open === 'notTaken' ? 'warning' : 'brand'}
          closeOnAction={false}
          isBusy={busy}
          onOpenChange={(o) => {
            if (!o) close();
          }}
          onCancel={close}
          primaryAction={{
            label: t(`quotes.dialog.${open}.submit`),
            variant: 'primary',
            onAction: submit,
          }}
        >
          <div className={styles.stack}>
            <p>{t(`quotes.dialog.${open}.lead`, { version })}</p>
            {open === 'copy' ? (
              <Select
                label={t('quotes.dialog.copy.target')}
                value={target}
                onChange={(v) => {
                  if (v === 'NEW_VERSION' || v === 'NEW_JOB') setTarget(v);
                }}
                options={[
                  { id: 'NEW_VERSION', label: t('quotes.dialog.copy.newVersion') },
                  { id: 'NEW_JOB', label: t('quotes.dialog.copy.newJob') },
                ]}
              />
            ) : null}
            {open === 'requote' ? (
              <Select
                label={t('quotes.dialog.requote.artefact')}
                value={artefact}
                onChange={(v) => {
                  if (v === 'IN_FORCE_NOW' || v === 'PINNED') setArtefact(v);
                }}
                options={[
                  { id: 'IN_FORCE_NOW', label: t('quotes.dialog.requote.inForceNow') },
                  { id: 'PINNED', label: t('quotes.dialog.requote.pinned') },
                ]}
              />
            ) : null}
            {open === 'notTaken' ? (
              <>
                <Select
                  label={t('quotes.dialog.notTaken.reason')}
                  isRequired
                  value={reason}
                  onChange={setReason}
                  errorMessage={
                    tried && !reason ? t('quotes.dialog.notTaken.reasonRequired') : undefined
                  }
                  options={notTakenReasons.map((r) => ({ id: r, label: t(`quotes.reasons.${r}`) }))}
                />
                <TextField
                  label={t('quotes.dialog.notTaken.text')}
                  value={text}
                  onChange={setText}
                />
              </>
            ) : null}
            {error ? <ProblemBanner error={error} title={t('quotes.failed')} /> : null}
          </div>
        </Dialog>
      ) : null}
    </>
  );
}
