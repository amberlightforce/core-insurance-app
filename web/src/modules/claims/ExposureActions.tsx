import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import type { ClaimView, ExposureView } from '../../api/types';
import { Button, Select, announce } from '../../design-system';
import { ActionDialog } from './ActionDialog';
import { useCloseExposure } from './api';
import file from './ClaimFile.module.css';
import { ClaimStatusPill } from './ClaimStatusPill';
import { closeOutcomes } from './codes';
import { CoverageDecision } from './CoverageDecision';
import { ReopenDialog } from './ReopenDialog';

type Open = { kind: 'close' | 'reopen' | 'coverage'; exposure: ExposureView } | null;

function CloseExposureDialog({
  claim,
  exposure,
  onClose,
}: {
  claim: ClaimView;
  exposure: ExposureView;
  onClose: () => void;
}) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const [outcome, setOutcome] = useState<string | null>(null);
  const [tried, setTried] = useState(false);
  const mutation = useCloseExposure(claim.summary.claimId);

  const submit = async () => {
    setTried(true);
    if (!outcome) return;
    const request = {
      exposureId: exposure.exposureId,
      expectedRecordVersion: claim.summary.recordVersion,
      outcome: outcome as (typeof closeOutcomes)[number],
    };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('exposureActions.closed', { number: exposure.exposureNumber }));
      onClose();
    } catch {
      // The close guard (open reserve, pending payment, clock) is shown in the dialog.
    }
  };

  return (
    <ActionDialog
      title={t('exposureActions.closeTitle')}
      lead={t('exposureActions.closeLead', { number: exposure.exposureNumber })}
      submitLabel={t('exposureActions.closeSubmit')}
      failedTitle={t('exposureActions.closeFailed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <Select
        label={t('close.outcome')}
        isRequired
        options={closeOutcomes.map((o) => ({ id: o, label: t(`codes.outcome.${o}`) }))}
        value={outcome}
        onChange={setOutcome}
        errorMessage={tried && !outcome ? t('close.errors.outcome') : undefined}
      />
    </ActionDialog>
  );
}

/**
 * Per-exposure actions of an open claim: close (D-CON-04 guard), reopen with a reason, coverage decision. The
 * buttons carry the exposure number so a screen reader hears which exposure they act on.
 */
export function ExposureActions({ claim }: { claim: ClaimView }) {
  const { t } = useTranslation('claims');
  const [open, setOpen] = useState<Open>(null);
  const close = () => {
    setOpen(null);
  };

  return (
    <>
      <ul className={file.exposureActions} aria-label={t('exposureActions.title')}>
        {claim.exposures.map((e) => (
          <li key={e.exposureId} className={file.exposureActionRow}>
            <span className={file.exposureActionHead}>
              <span className="ds-mono">{e.exposureNumber}</span>
              <ClaimStatusPill entity="exposure" status={e.status} />
            </span>
            <span className={file.exposureActionButtons}>
              {e.status === 'OPEN' ? (
                <Button
                  variant="secondary"
                  size="sm"
                  aria-label={t('exposureActions.closeNamed', { number: e.exposureNumber })}
                  onPress={() => {
                    setOpen({ kind: 'close', exposure: e });
                  }}
                >
                  {t('exposureActions.close')}
                </Button>
              ) : (
                <Button
                  variant="secondary"
                  size="sm"
                  aria-label={t('exposureActions.reopenNamed', { number: e.exposureNumber })}
                  onPress={() => {
                    setOpen({ kind: 'reopen', exposure: e });
                  }}
                >
                  {t('exposureActions.reopen')}
                </Button>
              )}
              <Button
                variant="secondary"
                size="sm"
                aria-label={t('exposureActions.coverageNamed', { number: e.exposureNumber })}
                onPress={() => {
                  setOpen({ kind: 'coverage', exposure: e });
                }}
              >
                {t('exposureActions.coverage')}
              </Button>
            </span>
          </li>
        ))}
      </ul>
      {open?.kind === 'close' ? (
        <CloseExposureDialog claim={claim} exposure={open.exposure} onClose={close} />
      ) : null}
      {open?.kind === 'reopen' ? (
        <ReopenDialog claim={claim} exposure={open.exposure} onClose={close} />
      ) : null}
      {open?.kind === 'coverage' ? (
        <CoverageDecision claim={claim} exposure={open.exposure} onClose={close} />
      ) : null}
    </>
  );
}
