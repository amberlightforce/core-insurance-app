import { parseDate, today } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Checkbox, DatePicker, TextField, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import styles from '../../staff/staff.module.css';
import { useReturnCommand } from './api';
import type { ReturnEnvelope, ReturnKind } from './types';

interface DialogProps {
  kind: ReturnKind;
  returnId: string;
  onClose: () => void;
  onDone: (response: ReturnEnvelope) => void;
}

/** Runs one return command; the server's problem (four-eyes, locks, legal status) stays in the dialog. */
function useDialogCommand(
  props: DialogProps,
  operation: Parameters<typeof useReturnCommand>[1],
  doneKey: string,
) {
  const { t } = useTranslation('finance');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useReturnCommand(props.kind, operation);
  const run = (body: Record<string, unknown>) => {
    mutation.mutate(
      { body, key: keyFor(body) },
      {
        onSuccess: (response) => {
          release();
          announce(t(doneKey));
          props.onDone(response);
        },
      },
    );
  };
  return { mutation, run };
}

const decimalPattern = /^-?\d+(\.\d{1,2})?$/;

/** fin.*Return.addAdjustment: a signed amount with a reason; an adjustment may explain a ledger-to-BIL difference. */
export function AdjustmentDialog(props: DialogProps) {
  const { t } = useTranslation('finance');
  const { mutation, run } = useDialogCommand(props, 'add-adjustment', 'returns.adjust.done');
  const [amount, setAmount] = useState('');
  const [reason, setReason] = useState('');
  const [evidence, setEvidence] = useState('');
  const [explains, setExplains] = useState(false);
  const [tried, setTried] = useState(false);
  const amountOk = decimalPattern.test(amount.trim()) && Number(amount) !== 0;
  const reasonOk = reason.trim() !== '';
  return (
    <ActionDialog
      title={t('returns.adjust.title')}
      lead={t('returns.adjust.lead')}
      submitLabel={t('returns.adjust.submit')}
      failedTitle={t('returns.adjust.failed')}
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        setTried(true);
        if (!amountOk || !reasonOk) return;
        run({
          returnId: props.returnId,
          amount: amount.trim(),
          reason: reason.trim(),
          ...(evidence.trim() ? { evidenceRef: evidence.trim() } : {}),
          ...(explains ? { explainsReconciliation: true } : {}),
        });
      }}
    >
      <TextField
        label={t('returns.adjust.amount')}
        helperText={t('returns.adjust.amountHelp')}
        mono
        value={amount}
        onChange={setAmount}
        errorMessage={tried && !amountOk ? t('returns.adjust.amountInvalid') : undefined}
      />
      <TextField
        label={t('returns.adjust.reason')}
        multiline
        maxLength={500}
        value={reason}
        onChange={setReason}
        errorMessage={tried && !reasonOk ? t('returns.adjust.reasonRequired') : undefined}
      />
      <TextField
        label={t('returns.adjust.evidence')}
        mono
        maxLength={120}
        value={evidence}
        onChange={setEvidence}
      />
      <Checkbox isSelected={explains} onChange={setExplains}>
        {t('returns.adjust.explains')}
      </Checkbox>
    </ActionDialog>
  );
}

/** fin.*Return.transition: submit for review, approve (a second user) or reject (comment required). */
export function TransitionDialog(props: DialogProps & { action: 'SUBMIT' | 'APPROVE' | 'REJECT' }) {
  const { t } = useTranslation('finance');
  const { action } = props;
  const { mutation, run } = useDialogCommand(
    props,
    'transition',
    `returns.transition.${action}.done`,
  );
  const [comment, setComment] = useState('');
  const [tried, setTried] = useState(false);
  const missing = action === 'REJECT' && comment.trim() === '';
  return (
    <ActionDialog
      title={t(`returns.transition.${action}.title`)}
      lead={t(`returns.transition.${action}.lead`)}
      submitLabel={t(`returns.transition.${action}.submit`)}
      failedTitle={t('returns.transition.failed')}
      tone={action === 'REJECT' ? 'danger' : 'brand'}
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        setTried(true);
        if (missing) return;
        run({
          returnId: props.returnId,
          action,
          ...(comment.trim() ? { comment: comment.trim() } : {}),
        });
      }}
    >
      <TextField
        label={t('returns.transition.comment')}
        multiline
        maxLength={1000}
        value={comment}
        onChange={setComment}
        errorMessage={tried && missing ? t('returns.transition.commentRequired') : undefined}
      />
    </ActionDialog>
  );
}

/** fin.*Return.recordFiling: the authority's filing reference and the filing date; the return is locked afterwards. */
export function FilingDialog(props: DialogProps) {
  const { t } = useTranslation('finance');
  const { mutation, run } = useDialogCommand(props, 'record-filing', 'returns.filing.done');
  const [reference, setReference] = useState('');
  const [filedOn, setFiledOn] = useState(() => today('Europe/Athens').toString());
  const [tried, setTried] = useState(false);
  const missing = reference.trim() === '';
  return (
    <ActionDialog
      title={t('returns.filing.title')}
      lead={t('returns.filing.lead')}
      submitLabel={t('returns.filing.submit')}
      failedTitle={t('returns.filing.failed')}
      tone="warning"
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        setTried(true);
        if (missing) return;
        run({ returnId: props.returnId, filingReference: reference.trim(), filedOn });
      }}
    >
      <TextField
        label={t('returns.filing.reference')}
        mono
        maxLength={120}
        value={reference}
        onChange={setReference}
        errorMessage={tried && missing ? t('returns.filing.referenceRequired') : undefined}
      />
      <DatePicker
        label={t('returns.filing.filedOn')}
        value={parseDate(filedOn)}
        onChange={(v) => {
          if (v) setFiledOn(v.toString());
        }}
      />
    </ActionDialog>
  );
}

const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** fin.*Return.requestPayment: asks billing to disburse the net payable to the authority. */
export function PaymentDialog(props: DialogProps) {
  const { t } = useTranslation('finance');
  const { mutation, run } = useDialogCommand(props, 'request-payment', 'returns.payment.done');
  const [party, setParty] = useState('');
  const [account, setAccount] = useState('');
  const [tried, setTried] = useState(false);
  const partyOk = uuidPattern.test(party.trim());
  const accountOk = uuidPattern.test(account.trim());
  return (
    <ActionDialog
      title={t('returns.payment.title')}
      lead={t('returns.payment.lead')}
      submitLabel={t('returns.payment.submit')}
      failedTitle={t('returns.payment.failed')}
      tone="warning"
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        setTried(true);
        if (!partyOk || !accountOk) return;
        run({
          returnId: props.returnId,
          payeePartyId: party.trim(),
          payeeAccountId: account.trim(),
        });
      }}
    >
      <div className={styles.stack}>
        <TextField
          label={t('returns.payment.party')}
          helperText={t('returns.payment.uuidHelp')}
          mono
          value={party}
          onChange={setParty}
          errorMessage={tried && !partyOk ? t('returns.payment.uuidInvalid') : undefined}
        />
        <TextField
          label={t('returns.payment.account')}
          helperText={t('returns.payment.uuidHelp')}
          mono
          value={account}
          onChange={setAccount}
          errorMessage={tried && !accountOk ? t('returns.payment.uuidInvalid') : undefined}
        />
      </div>
    </ActionDialog>
  );
}
