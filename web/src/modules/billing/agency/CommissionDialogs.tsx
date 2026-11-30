import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { TextField, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import { useFormat } from '../../staff/useFormat';
import {
  approveCommission,
  runCommissionPayments,
  useAgencyMutation,
  type CommissionRunPaymentsResponse,
  type CommissionStatement,
} from './api';

const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** Approve a calculated statement for payment: a second person, never the one who calculated its lines. */
export function ApproveDialog({
  statement,
  onClose,
  onDone,
}: {
  statement: CommissionStatement;
  onClose: () => void;
  onDone: () => void;
}) {
  const { t } = useTranslation('billing');
  const fmt = useFormat();
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useAgencyMutation(approveCommission, () => {
    release();
    announce(t('commission.approve.done'));
    onDone();
  });
  return (
    <ActionDialog
      title={t('commission.approve.title')}
      lead={t('commission.approve.lead', {
        producer: statement.producerCode,
        period: statement.period,
        amount: fmt.money(statement.commission),
      })}
      submitLabel={t('commission.approve.submit')}
      failedTitle={t('commission.approve.failed')}
      isBusy={mutation.isPending}
      error={mutation.error}
      onSubmit={() => {
        const request = { statementId: statement.statementId };
        mutation.mutate({ request, key: keyFor(request) });
      }}
      onClose={onClose}
    />
  );
}

/** Pay the approved, undisputed commission through a disbursement, netted against what the intermediary owes. */
export function RunPaymentsDialog({
  statement,
  onClose,
  onDone,
}: {
  statement: CommissionStatement;
  onClose: () => void;
  onDone: (response: CommissionRunPaymentsResponse) => void;
}) {
  const { t } = useTranslation('billing');
  const { keyFor, release } = useIdempotencyKey();
  const [partyId, setPartyId] = useState('');
  const [accountId, setAccountId] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = useAgencyMutation(runCommissionPayments, (response) => {
    release();
    announce(t(`commission.payments.outcome.${response.outcome}.title`));
    onDone(response);
  });
  const partyOk = uuidPattern.test(partyId.trim());
  const accountOk = uuidPattern.test(accountId.trim());

  const submit = () => {
    setTried(true);
    if (!partyOk || !accountOk) return;
    const request = {
      producerCode: statement.producerCode,
      period: statement.period,
      currency: statement.currency,
      payeePartyId: partyId.trim(),
      payeeAccountId: accountId.trim(),
    };
    mutation.mutate({ request, key: keyFor(request) });
  };

  return (
    <ActionDialog
      title={t('commission.payments.title')}
      lead={t('commission.payments.lead', {
        producer: statement.producerCode,
        period: statement.period,
      })}
      submitLabel={t('commission.payments.submit')}
      failedTitle={t('commission.payments.failed')}
      isBusy={mutation.isPending}
      error={mutation.error}
      onSubmit={submit}
      onClose={onClose}
    >
      <TextField
        label={t('commission.payments.payeeParty')}
        isRequired
        value={partyId}
        onChange={setPartyId}
        errorMessage={tried && !partyOk ? t('commission.payments.idInvalid') : undefined}
      />
      <TextField
        label={t('commission.payments.payeeAccount')}
        isRequired
        value={accountId}
        onChange={setAccountId}
        errorMessage={tried && !accountOk ? t('commission.payments.idInvalid') : undefined}
      />
    </ActionDialog>
  );
}
