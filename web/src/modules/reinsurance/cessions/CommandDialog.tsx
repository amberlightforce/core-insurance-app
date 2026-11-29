import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Banner, Checkbox, TextField, announce, toast } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import styles from '../Reinsurance.module.css';
import { useRefreshCessions } from './api';

export interface CommandDialogProps<Result> {
  title: string;
  lead: string;
  submitLabel: string;
  failedTitle: string;
  doneMessage: string;
  /** Text field for the assignee (assign) before the reason. */
  assigneeLabel?: string;
  reasonLabel: string;
  reasonRequired: boolean;
  /** Offers the Dry-Run switch (on by default): the server computes the outcome and rolls it back. */
  dryRunnable: boolean;
  run: (input: {
    reason: string;
    assignee: string;
    dryRun: boolean;
    key: string;
  }) => Promise<Result>;
  /** What a dry run would do, shown in the dialog (the dialog stays open). */
  renderPreview?: (result: Result) => ReactNode;
  onClose: () => void;
}

/**
 * The shared shell of the rerun, assign and resolve commands: a reason (required where the API says so), a Dry-Run
 * switch that is on by default, and the API's own problem in place. A dry run shows its outcome and keeps the dialog
 * open; a real run refreshes the reads, announces and closes.
 */
export function CommandDialog<Result>(props: CommandDialogProps<Result>) {
  const { t } = useTranslation('reinsurance');
  const refresh = useRefreshCessions();
  const { keyFor, release } = useIdempotencyKey();
  const [reason, setReason] = useState('');
  const [assignee, setAssignee] = useState('');
  const [dryRun, setDryRun] = useState(props.dryRunnable);
  const [tried, setTried] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [preview, setPreview] = useState<{ result: Result } | null>(null);

  const reasonMissing = props.reasonRequired && reason.trim() === '';
  const assigneeMissing = props.assigneeLabel !== undefined && assignee.trim() === '';

  const submit = async () => {
    setTried(true);
    if (reasonMissing || assigneeMissing) return;
    setBusy(true);
    setError(null);
    try {
      const key = keyFor({ reason: reason.trim(), assignee: assignee.trim(), dryRun });
      const result = await props.run({
        reason: reason.trim(),
        assignee: assignee.trim(),
        dryRun,
        key,
      });
      release();
      if (dryRun) {
        setPreview({ result });
        announce(t('cessions.dryRun.announce'));
        return;
      }
      void refresh();
      announce(props.doneMessage);
      toast.success({ title: props.doneMessage });
      props.onClose();
    } catch (caught) {
      setError(caught);
    } finally {
      setBusy(false);
    }
  };

  return (
    <ActionDialog
      title={props.title}
      lead={props.lead}
      submitLabel={dryRun ? t('cessions.dryRun.submit') : props.submitLabel}
      failedTitle={props.failedTitle}
      isBusy={busy}
      error={error}
      onSubmit={() => void submit()}
      onClose={props.onClose}
    >
      {props.assigneeLabel !== undefined ? (
        <TextField
          label={props.assigneeLabel}
          isRequired
          value={assignee}
          onChange={setAssignee}
          maxLength={200}
          errorMessage={tried && assigneeMissing ? t('cessions.errors.assignee') : undefined}
        />
      ) : null}
      <TextField
        label={props.reasonLabel}
        multiline
        minRows={2}
        isRequired={props.reasonRequired}
        value={reason}
        onChange={(value) => {
          setReason(value);
          setPreview(null);
        }}
        maxLength={1000}
        errorMessage={tried && reasonMissing ? t('cessions.errors.reason') : undefined}
      />
      {props.dryRunnable ? (
        <Checkbox
          isSelected={dryRun}
          onChange={(value) => {
            setDryRun(value);
            setPreview(null);
          }}
          description={t('cessions.dryRun.hint')}
        >
          {t('cessions.dryRun.label')}
        </Checkbox>
      ) : null}
      {preview ? (
        <Banner variant="info" live="status" title={t('cessions.dryRun.title')}>
          <div className={styles.sodNote}>
            <span>{t('cessions.dryRun.body')}</span>
            {props.renderPreview?.(preview.result)}
          </div>
        </Banner>
      ) : null}
    </ActionDialog>
  );
}
