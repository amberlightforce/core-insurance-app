import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Dialog, Select, TextField, announce, toast } from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import styles from '../submissions/Submissions.module.css';
import { useReturnCommand, type AnnualReturnView, type ReturnCommand } from './api';

export type ReturnAction =
  'validate' | 'request' | 'approve' | 'reject' | 'submit' | 'receipt' | 'amend';

/**
 * One lifecycle command of an annual return in a dialog. The server decides what is allowed (state, blocking
 * findings, maker-checker, legal status in Production): its answer is shown in place and the dialog stays open.
 */
export function ReturnActionDialog({
  action,
  value,
  onClose,
}: {
  action: ReturnAction;
  value: AnnualReturnView;
  onClose: () => void;
}) {
  const { t } = useTranslation('compliance');
  const navigate = useNavigate();
  const { keyFor, release } = useIdempotencyKey();
  const run = useReturnCommand();
  const id = value.returnId;
  const [text, setText] = useState('');
  const [channel, setChannel] = useState('MANUAL_UPLOAD');
  const [reference, setReference] = useState('');
  const [filer, setFiler] = useState('');
  const [outcome, setOutcome] = useState('ACKNOWLEDGED');
  const [tried, setTried] = useState(false);

  const errors = {
    text: (action === 'reject' || action === 'amend') && text.trim() === '',
    channel: action === 'submit' && channel.trim() === '',
    reference: (action === 'submit' || action === 'receipt') && reference.trim() === '',
  };
  const invalid = Object.values(errors).some(Boolean);
  const opt = (key: string, v: string) => (v.trim() ? { [key]: v.trim() } : {});

  const build = (): ReturnCommand => {
    switch (action) {
      case 'validate':
        return { name: 'validate', body: { id } };
      case 'request':
        return { name: 'approve', body: { id, decision: 'REQUEST', ...opt('comment', text) } };
      case 'approve':
        return { name: 'approve', body: { id, decision: 'APPROVE', ...opt('comment', text) } };
      case 'reject':
        return { name: 'approve', body: { id, decision: 'REJECT', comment: text.trim() } };
      case 'submit':
        return {
          name: 'submit',
          body: {
            id,
            channel: channel.trim(),
            filingReference: reference.trim(),
            ...opt('filer', filer),
          },
        };
      case 'receipt':
        return {
          name: 'record-receipt',
          body: { id, outcome, reference: reference.trim(), ...opt('note', text) },
        };
      case 'amend':
        return { name: 'amend', body: { id, reason: text.trim() } };
    }
  };

  const submit = async () => {
    setTried(true);
    if (invalid) return;
    const command = build();
    // A rejected promise keeps the dialog open and is shown below by the mutation's error.
    const result = await run.mutateAsync({ command, key: keyFor(command) });
    release();
    const done = t(`returns.actions.${action}.done`);
    announce(done);
    toast.success({ title: done, description: result.annualReturn.number });
    onClose();
    if (action === 'amend') void navigate(`/compliance/returns/${result.annualReturn.returnId}`);
  };

  const needsText = ['request', 'approve', 'reject', 'receipt', 'amend'].includes(action);
  const textRequired = action === 'reject' || action === 'amend';
  const destructive = action === 'reject';

  return (
    <Dialog
      isOpen
      title={t(`returns.actions.${action}.title`)}
      size="md"
      tone={destructive ? 'danger' : 'brand'}
      closeOnAction={false}
      isBusy={run.isPending}
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      onCancel={onClose}
      cancelLabel={t('returns.actions.cancelButton')}
      primaryAction={{
        label: t(`returns.actions.${action}.submit`),
        variant: destructive ? 'danger' : 'primary',
        onAction: submit,
      }}
    >
      <div className={styles.form}>
        <p>{t(`returns.actions.${action}.lead`)}</p>
        {action === 'submit' ? (
          <>
            <TextField
              label={t('returns.filing.channel')}
              isRequired
              value={channel}
              onChange={setChannel}
              errorMessage={tried && errors.channel ? t('returns.required') : undefined}
            />
            <TextField
              label={t('returns.filing.reference')}
              isRequired
              mono
              value={reference}
              onChange={setReference}
              errorMessage={tried && errors.reference ? t('returns.required') : undefined}
            />
            <TextField label={t('returns.filing.filer')} value={filer} onChange={setFiler} />
          </>
        ) : null}
        {action === 'receipt' ? (
          <>
            <Select
              label={t('returns.receipt.outcome')}
              options={['ACKNOWLEDGED', 'REJECTED'].map((o) => ({
                id: o,
                label: t(`returns.status.${o}`),
              }))}
              value={outcome}
              onChange={(v) => {
                if (v) setOutcome(v);
              }}
            />
            <TextField
              label={t('returns.receipt.reference')}
              isRequired
              mono
              value={reference}
              onChange={setReference}
              errorMessage={tried && errors.reference ? t('returns.required') : undefined}
            />
          </>
        ) : null}
        {needsText ? (
          <TextField
            label={t(
              action === 'amend'
                ? 'returns.actions.amend.reason'
                : textRequired
                  ? 'returns.comment'
                  : 'returns.note',
            )}
            isRequired={textRequired}
            multiline
            minRows={2}
            value={text}
            onChange={setText}
            errorMessage={tried && errors.text ? t('returns.required') : undefined}
          />
        ) : null}
        {run.isError ? <ProblemBanner error={run.error} /> : null}
      </div>
    </Dialog>
  );
}
