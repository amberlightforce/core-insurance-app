import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import type { ClaimView, ExposureView } from '../../api/types';
import { Select, announce } from '../../design-system';
import { ActionDialog } from './ActionDialog';
import { useReopenClaim, useReopenExposure } from './api';
import { reopenReasons } from './codes';

/**
 * Reopen a closed claim (clm.Claim.reopen) or exposure (clm.Exposure.reopen): both need a reason code. A claim
 * reopen needs the CLM.REOPEN authority; a refusal is shown in place and the chosen reason is kept.
 */
export function ReopenDialog({
  claim,
  exposure,
  onClose,
}: {
  claim: ClaimView;
  exposure?: ExposureView;
  onClose: () => void;
}) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const [reason, setReason] = useState<string | null>(null);
  const [tried, setTried] = useState(false);
  const claimId = claim.summary.claimId;
  const reopenClaim = useReopenClaim(claimId);
  const reopenExposure = useReopenExposure(claimId);
  const mutation = exposure ? reopenExposure : reopenClaim;
  const kind = exposure ? 'exposure' : 'claim';

  const submit = async () => {
    setTried(true);
    if (!reason) return;
    const expectedRecordVersion = claim.summary.recordVersion;
    try {
      if (exposure) {
        const request = {
          exposureId: exposure.exposureId,
          expectedRecordVersion,
          reasonCode: reason,
        };
        await reopenExposure.mutateAsync({ request, key: keyFor(request) });
      } else {
        const request = { claimId, expectedRecordVersion, reasonCode: reason };
        await reopenClaim.mutateAsync({ request, key: keyFor(request) });
      }
      release();
      announce(t(`reopen.${kind}.done`));
      onClose();
    } catch {
      // Shown in the dialog; the input is kept for the retry.
    }
  };

  return (
    <ActionDialog
      title={t(`reopen.${kind}.title`)}
      lead={t(`reopen.${kind}.lead`, { number: exposure?.exposureNumber })}
      submitLabel={t(`reopen.${kind}.submit`)}
      failedTitle={t(`reopen.${kind}.failed`)}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <Select
        label={t('reopen.reason')}
        isRequired
        options={reopenReasons.map((r) => ({ id: r, label: t(`codes.reopenReason.${r}`) }))}
        value={reason}
        onChange={setReason}
        errorMessage={tried && !reason ? t('reopen.errors.reason') : undefined}
      />
    </ActionDialog>
  );
}
