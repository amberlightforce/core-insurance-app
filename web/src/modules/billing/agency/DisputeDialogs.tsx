import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { TextField, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import {
  disputeCommission,
  disputeItems,
  useAgencyMutation,
  type AccountCurrentDisputeResponse,
  type CommissionDisputeResponse,
} from './api';

/**
 * Dispute of account-current items or commission lines on the intermediary's behalf: a reason is required,
 * the disputed rows are held (not paid, not counted) until the dispute is resolved.
 */
export function DisputeDialog({
  kind,
  statementId,
  ids,
  onClose,
  onDone,
}: {
  kind: 'items' | 'lines';
  statementId: string;
  ids: readonly string[];
  onClose: () => void;
  onDone: (held: number) => void;
}) {
  const { t } = useTranslation('billing');
  const { keyFor, release } = useIdempotencyKey();
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const itemMutation = useAgencyMutation(disputeItems, (r: AccountCurrentDisputeResponse) => {
    release();
    announce(t('agency.dispute.done'));
    onDone(r.heldItems.length);
  });
  const lineMutation = useAgencyMutation(disputeCommission, (r: CommissionDisputeResponse) => {
    release();
    announce(t('agency.dispute.done'));
    onDone(r.heldLines.length);
  });
  const mutation = kind === 'items' ? itemMutation : lineMutation;
  const reasonMissing = reason.trim() === '';

  const submit = () => {
    setTried(true);
    if (reasonMissing) return;
    if (kind === 'items') {
      const request = { statementId, itemIds: [...ids], reason: reason.trim() };
      itemMutation.mutate({ request, key: keyFor(request) });
    } else {
      const request = { statementId, lineIds: [...ids], reason: reason.trim() };
      lineMutation.mutate({ request, key: keyFor(request) });
    }
  };

  return (
    <ActionDialog
      title={t('agency.dispute.title')}
      lead={t(kind === 'items' ? 'agency.dispute.leadItems' : 'agency.dispute.leadLines', {
        count: ids.length,
      })}
      submitLabel={t('agency.dispute.submit')}
      failedTitle={t('agency.dispute.failed')}
      tone="warning"
      isBusy={mutation.isPending}
      error={mutation.error}
      onSubmit={submit}
      onClose={onClose}
    >
      <TextField
        label={t('agency.dispute.reason')}
        isRequired
        multiline
        maxLength={1000}
        value={reason}
        onChange={setReason}
        errorMessage={tried && reasonMissing ? t('agency.dispute.reasonRequired') : undefined}
      />
    </ActionDialog>
  );
}
