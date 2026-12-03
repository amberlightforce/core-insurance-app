import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { TextField, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import { useAcceptBreaks, useMatchBreak } from './api';

/** fin.Close.acceptBreak: the open breaks of the month are accepted for the close, with a reason that is audited. */
export function AcceptBreaksDialog(props: {
  period: string;
  openBreaks: number;
  onClose: () => void;
  onDone: () => void;
}) {
  const { t } = useTranslation('finance');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useAcceptBreaks();
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const missing = reason.trim() === '';
  return (
    <ActionDialog
      title={t('recon.accept.title', { period: props.period })}
      lead={t('recon.accept.lead', { count: props.openBreaks })}
      submitLabel={t('recon.accept.submit')}
      failedTitle={t('recon.accept.failed')}
      tone="warning"
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        setTried(true);
        if (missing) return;
        const body = { period: props.period, reason: reason.trim() };
        mutation.mutate(
          { body, key: keyFor(body) },
          {
            onSuccess: () => {
              release();
              announce(t('recon.accept.done', { period: props.period }));
              props.onDone();
            },
          },
        );
      }}
    >
      <TextField
        label={t('recon.reason')}
        helperText={t('recon.accept.reasonHelp')}
        multiline
        maxLength={1000}
        value={reason}
        onChange={setReason}
        errorMessage={tried && missing ? t('recon.reasonRequired') : undefined}
      />
    </ActionDialog>
  );
}

/** fin.Reconciliation.match: one OPEN break is explained and cleared by hand. */
export function MatchBreakDialog(props: {
  breakId: string;
  onClose: () => void;
  onDone: () => void;
}) {
  const { t } = useTranslation('finance');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useMatchBreak();
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const missing = reason.trim() === '';
  return (
    <ActionDialog
      title={t('recon.match.title')}
      lead={t('recon.match.lead')}
      submitLabel={t('recon.match.submit')}
      failedTitle={t('recon.match.failed')}
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        setTried(true);
        if (missing) return;
        const body = { breakId: props.breakId, reason: reason.trim() };
        mutation.mutate(
          { body, key: keyFor(body) },
          {
            onSuccess: () => {
              release();
              announce(t('recon.match.done'));
              props.onDone();
            },
          },
        );
      }}
    >
      <TextField
        label={t('recon.reason')}
        helperText={t('recon.match.reasonHelp')}
        multiline
        maxLength={1000}
        value={reason}
        onChange={setReason}
        errorMessage={tried && missing ? t('recon.reasonRequired') : undefined}
      />
    </ActionDialog>
  );
}
