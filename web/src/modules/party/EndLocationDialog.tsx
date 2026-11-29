import { parseDate } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import { DatePicker, announce } from '../../design-system';
import { useRemoveLocation } from './api';
import { PartyActionDialog } from './PartyActionDialog';

/** End an address or contact point (pty.Location.remove): it stops applying from the date, the history is kept. */
export function EndLocationDialog({
  partyId,
  recordVersion,
  locationId,
  label,
  onClose,
}: {
  partyId: string;
  recordVersion: number;
  locationId: string;
  /** What is being ended, shown in the lead text (address lines or contact value). */
  label: string;
  onClose: () => void;
}) {
  const { t } = useTranslation('party');
  const { keyFor, release } = useIdempotencyKey();
  const [validTo, setValidTo] = useState('');
  const remove = useRemoveLocation(partyId);

  const submit = async () => {
    const request = {
      locationId,
      ...(validTo ? { validTo } : {}),
      expectedRecordVersion: recordVersion,
    };
    try {
      await remove.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('location.end.done'));
      onClose();
    } catch {
      // Shown in the dialog; the input is kept for the retry.
    }
  };

  return (
    <PartyActionDialog
      title={t('location.end.title')}
      lead={t('location.end.lead', { label })}
      submitLabel={t('location.end.submit')}
      failedTitle={t('location.end.failed')}
      tone="danger"
      isBusy={remove.isPending}
      error={remove.isError ? remove.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <DatePicker
        label={t('location.end.endsOn')}
        description={t('location.end.endsOnHelp')}
        value={validTo ? parseDate(validTo) : null}
        onChange={(date) => {
          setValidTo(date ? date.toString() : '');
        }}
      />
    </PartyActionDialog>
  );
}
