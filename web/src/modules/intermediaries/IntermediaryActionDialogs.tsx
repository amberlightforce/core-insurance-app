import { parseDate } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import type { IntermediaryView } from '../../api/types';
import { DatePicker, TextField, announce } from '../../design-system';
import { PartyActionDialog } from '../party/PartyActionDialog';
import { useActivateIntermediary, useSuspendIntermediary, useTerminateIntermediary } from './api';

type Mode = 'suspend' | 'terminate';

/**
 * Suspend or terminate an intermediary: a reason is required (the API's `reason` is audited), terminate also takes
 * the effective date and warns that every producer code ends. The dialog shows the API's own problem in place.
 */
export function IntermediaryReasonDialog({
  mode,
  intermediary,
  onClose,
}: {
  mode: Mode;
  intermediary: IntermediaryView;
  onClose: () => void;
}) {
  const { t } = useTranslation('intermediaries');
  const { keyFor, release } = useIdempotencyKey();
  const [reason, setReason] = useState('');
  const [effectiveDate, setEffectiveDate] = useState('');
  const [touched, setTouched] = useState(false);
  const suspend = useSuspendIntermediary(intermediary.intermediaryId);
  const terminate = useTerminateIntermediary(intermediary.intermediaryId);
  const mutation = mode === 'suspend' ? suspend : terminate;
  const missing = touched && reason.trim() === '';

  const submit = async () => {
    setTouched(true);
    if (reason.trim() === '') return;
    const base = {
      intermediaryId: intermediary.intermediaryId,
      expectedRecordVersion: intermediary.recordVersion,
      reason: reason.trim(),
    };
    try {
      if (mode === 'suspend') {
        const request = base;
        await suspend.mutateAsync({ request, key: keyFor(request) });
      } else {
        const request = { ...base, ...(effectiveDate ? { effectiveDate } : {}) };
        await terminate.mutateAsync({ request, key: keyFor(request) });
      }
      release();
      announce(t(`${mode}.done`, { name: intermediary.name }));
      onClose();
    } catch {
      // Shown in the dialog; the input is kept for the retry.
    }
  };

  return (
    <PartyActionDialog
      title={t(`${mode}.title`)}
      lead={t(`${mode}.lead`, { name: intermediary.name, code: intermediary.producerCode })}
      submitLabel={t(`${mode}.submit`)}
      failedTitle={t(`${mode}.failed`)}
      tone={mode === 'terminate' ? 'danger' : 'brand'}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <TextField
        label={t('reason.label')}
        isRequired
        multiline
        minRows={2}
        maxLength={500}
        value={reason}
        onChange={setReason}
        {...(missing ? { errorMessage: t('reason.required') } : {})}
      />
      {mode === 'terminate' ? (
        <DatePicker
          label={t('terminate.effectiveDate')}
          description={t('terminate.effectiveDateHelp')}
          value={effectiveDate ? parseDate(effectiveDate) : null}
          onChange={(date) => {
            setEffectiveDate(date ? date.toString() : '');
          }}
        />
      ) : null}
    </PartyActionDialog>
  );
}

/** Onboarding to Active (pty.Intermediary.update). */
export function ActivateIntermediaryDialog({
  intermediary,
  onClose,
}: {
  intermediary: IntermediaryView;
  onClose: () => void;
}) {
  const { t } = useTranslation('intermediaries');
  const { keyFor, release } = useIdempotencyKey();
  const activate = useActivateIntermediary(intermediary.intermediaryId);
  const submit = async () => {
    const request = {
      status: 'ACTIVE' as const,
      expectedRecordVersion: intermediary.recordVersion,
    };
    try {
      await activate.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('activate.done', { name: intermediary.name }));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };
  return (
    <PartyActionDialog
      title={t('activate.title')}
      lead={t('activate.lead', { name: intermediary.name })}
      submitLabel={t('activate.submit')}
      failedTitle={t('activate.failed')}
      isBusy={activate.isPending}
      error={activate.isError ? activate.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    />
  );
}
