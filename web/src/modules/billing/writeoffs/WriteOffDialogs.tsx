import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { CurrencyField, TextField, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import { useFormat } from '../../staff/useFormat';
import {
  decideWriteOff,
  postWriteOff,
  proposeWriteOff,
  useWriteOffMutation,
  type WriteOffProposeRequest,
  type WriteOffView,
} from './api';

const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const reasonPattern = /^[A-Z0-9_]{2,40}$/;

export function ProposeDialog({
  onClose,
  onDone,
}: {
  onClose: () => void;
  onDone: (writeOff: WriteOffView) => void;
}) {
  const { t } = useTranslation('billing');
  const { keyFor, release } = useIdempotencyKey();
  const [invoiceId, setInvoiceId] = useState('');
  const [amount, setAmount] = useState<string | null>(null);
  const [reason, setReason] = useState('SMALL_BALANCE');
  const [comment, setComment] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = useWriteOffMutation(proposeWriteOff, (response) => {
    release();
    announce(t('writeOffs.propose.done'));
    onDone(response.writeOff);
  });
  const invoiceOk = uuidPattern.test(invoiceId.trim());
  const reasonOk = reasonPattern.test(reason.trim());

  const submit = () => {
    setTried(true);
    if (!invoiceOk || !reasonOk || amount === null) return;
    const request: WriteOffProposeRequest = {
      invoiceId: invoiceId.trim(),
      amount: { amount, currency: 'EUR' },
      reasonCode: reason.trim(),
      ...(comment.trim() ? { comment: comment.trim() } : {}),
    };
    mutation.mutate({ request, key: keyFor(request) });
  };

  return (
    <ActionDialog
      title={t('writeOffs.propose.title')}
      lead={t('writeOffs.propose.lead')}
      submitLabel={t('writeOffs.propose.submit')}
      failedTitle={t('writeOffs.propose.failed')}
      isBusy={mutation.isPending}
      error={mutation.error}
      onSubmit={submit}
      onClose={onClose}
    >
      <TextField
        label={t('writeOffs.propose.invoiceId')}
        isRequired
        value={invoiceId}
        onChange={setInvoiceId}
        errorMessage={tried && !invoiceOk ? t('writeOffs.propose.invoiceInvalid') : undefined}
      />
      <CurrencyField
        label={t('writeOffs.propose.amount')}
        isRequired
        value={amount}
        onChange={setAmount}
        {...(tried && amount === null
          ? { errorMessage: t('writeOffs.propose.amountRequired') }
          : {})}
      />
      <TextField
        label={t('writeOffs.propose.reason')}
        helperText={t('writeOffs.propose.reasonHelp')}
        isRequired
        maxLength={40}
        value={reason}
        onChange={(v) => {
          setReason(v.toUpperCase());
        }}
        errorMessage={tried && !reasonOk ? t('writeOffs.propose.reasonInvalid') : undefined}
      />
      <TextField
        label={t('writeOffs.propose.comment')}
        multiline
        maxLength={500}
        value={comment}
        onChange={setComment}
      />
    </ActionDialog>
  );
}

export function DecideDialog({
  writeOff,
  decision,
  onClose,
  onDone,
}: {
  writeOff: WriteOffView;
  decision: 'APPROVE' | 'REJECT';
  onClose: () => void;
  onDone: (writeOff: WriteOffView) => void;
}) {
  const { t } = useTranslation('billing');
  const fmt = useFormat();
  const { keyFor, release } = useIdempotencyKey();
  const [comment, setComment] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = useWriteOffMutation(decideWriteOff, (response) => {
    release();
    announce(
      decision === 'APPROVE' ? t('writeOffs.decide.approved') : t('writeOffs.decide.rejected'),
    );
    onDone(response.writeOff);
  });
  const needComment = decision === 'REJECT' && comment.trim() === '';

  const submit = () => {
    setTried(true);
    if (needComment) return;
    const request = {
      writeOffId: writeOff.writeOffId,
      decision,
      ...(comment.trim() ? { comment: comment.trim() } : {}),
    };
    mutation.mutate({ request, key: keyFor(request) });
  };

  return (
    <ActionDialog
      title={t(
        decision === 'APPROVE' ? 'writeOffs.decide.approveTitle' : 'writeOffs.decide.rejectTitle',
      )}
      lead={t('writeOffs.decide.lead', {
        amount: fmt.money(writeOff.amount),
        invoice: writeOff.invoiceNumber ?? writeOff.invoiceId.slice(0, 8),
      })}
      submitLabel={t(
        decision === 'APPROVE' ? 'writeOffs.decide.approve' : 'writeOffs.decide.reject',
      )}
      failedTitle={t('writeOffs.decide.failed')}
      tone={decision === 'REJECT' ? 'danger' : 'brand'}
      isBusy={mutation.isPending}
      error={mutation.error}
      onSubmit={submit}
      onClose={onClose}
    >
      <TextField
        label={t('writeOffs.decide.comment')}
        multiline
        maxLength={500}
        value={comment}
        onChange={setComment}
        errorMessage={tried && needComment ? t('writeOffs.decide.commentRequired') : undefined}
      />
    </ActionDialog>
  );
}

export function PostDialog({
  writeOff,
  onClose,
  onDone,
}: {
  writeOff: WriteOffView;
  onClose: () => void;
  onDone: (writeOff: WriteOffView) => void;
}) {
  const { t } = useTranslation('billing');
  const fmt = useFormat();
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useWriteOffMutation(postWriteOff, (response) => {
    release();
    announce(t('writeOffs.post.done'));
    onDone(response.writeOff);
  });
  return (
    <ActionDialog
      title={t('writeOffs.post.title')}
      lead={t('writeOffs.post.lead', {
        amount: fmt.money(writeOff.amount),
        invoice: writeOff.invoiceNumber ?? writeOff.invoiceId.slice(0, 8),
      })}
      submitLabel={t('writeOffs.post.submit')}
      failedTitle={t('writeOffs.post.failed')}
      isBusy={mutation.isPending}
      error={mutation.error}
      onSubmit={() => {
        const request = { writeOffId: writeOff.writeOffId };
        mutation.mutate({ request, key: keyFor(request) });
      }}
      onClose={onClose}
    />
  );
}
