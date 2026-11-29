import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { TextField, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import { useDecide, useWithdraw, type ApprovalView } from './api';

export type DialogKind = 'Approve' | 'Reject' | 'Withdraw';

/**
 * The reason dialog of approve, reject and withdraw. A comment is required for all three; the API's own refusal
 * (stale hash, authority, PLT-ERR-SELF-APPROVAL) is shown inside the dialog and the input is kept.
 */
export function ApprovalDialog({
  kind,
  request,
  onClose,
}: {
  kind: DialogKind;
  request: ApprovalView;
  onClose: () => void;
}) {
  const { t } = useTranslation('platform');
  const { keyFor, release } = useIdempotencyKey();
  const [comment, setComment] = useState('');
  const [tried, setTried] = useState(false);
  const decide = useDecide();
  const withdraw = useWithdraw();
  const mutation = kind === 'Withdraw' ? withdraw : decide;

  const submit = async () => {
    setTried(true);
    const text = comment.trim();
    if (text.length === 0) return;
    try {
      if (kind === 'Withdraw') {
        const body = { approvalRequestId: request.requestId, reason: text };
        await withdraw.mutateAsync({ request: body, key: keyFor(body) });
      } else {
        const body = {
          requestId: request.requestId,
          decision: kind,
          payloadHash: request.payloadHash,
          comment: text,
        };
        await decide.mutateAsync({ request: body, key: keyFor(body) });
      }
      release();
      announce(t(`approvals.dialog.${kind}.done`));
      onClose();
    } catch {
      // Shown in the dialog; the comment is kept for the retry.
    }
  };

  return (
    <ActionDialog
      title={t(`approvals.dialog.${kind}.title`)}
      lead={t(`approvals.dialog.${kind}.lead`, { type: request.type })}
      submitLabel={t(`approvals.dialog.${kind}.submit`)}
      failedTitle={t(`approvals.dialog.${kind}.failed`)}
      tone={kind === 'Approve' ? 'brand' : kind === 'Reject' ? 'danger' : 'warning'}
      isBusy={mutation.isPending}
      error={mutation.error}
      onSubmit={() => {
        void submit();
      }}
      onClose={onClose}
    >
      <TextField
        label={t('approvals.dialog.comment')}
        multiline
        minRows={3}
        maxLength={1024}
        value={comment}
        onChange={setComment}
        isRequired
        {...(tried && comment.trim().length === 0
          ? { errorMessage: t('approvals.dialog.commentRequired') }
          : {})}
      />
    </ActionDialog>
  );
}
