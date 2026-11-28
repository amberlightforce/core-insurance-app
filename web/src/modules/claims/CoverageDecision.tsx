import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import type { ClaimView, ExposureView } from '../../api/types';
import { Select, TextField, announce } from '../../design-system';
import { ActionDialog } from './ActionDialog';
import { useDecideCoverage } from './api';
import { coverageOutcomes, coverageReasons } from './codes';

type Outcome = (typeof coverageOutcomes)[number];

/**
 * Coverage decision on one exposure (clm.Coverage.decide): COVERED, DENIED (blocks new payment sets) or
 * RESERVATION_OF_RIGHTS (moves the claim under investigation), with a reason code. Authority and four-eyes
 * refusals come back as the shared problem banner.
 */
export function CoverageDecision({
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
  const [outcome, setOutcome] = useState<Outcome | null>(null);
  const [reason, setReason] = useState<string | null>(null);
  const [comment, setComment] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = useDecideCoverage(claim.summary.claimId);

  const submit = async () => {
    setTried(true);
    if (!outcome || !reason) return;
    const request = {
      claimId: claim.summary.claimId,
      exposureId: exposure.exposureId,
      outcome,
      reasonCode: reason,
      ...(comment.trim() ? { comment: comment.trim() } : {}),
    };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('coverageDecision.done', { number: exposure.exposureNumber }));
      onClose();
    } catch {
      // Shown in the dialog; the input is kept for the retry.
    }
  };

  return (
    <ActionDialog
      title={t('coverageDecision.title')}
      lead={t('coverageDecision.lead', { number: exposure.exposureNumber })}
      submitLabel={t('coverageDecision.submit')}
      failedTitle={t('coverageDecision.failed')}
      tone={outcome === 'DENIED' ? 'danger' : 'brand'}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <Select
        label={t('coverageDecision.outcome')}
        isRequired
        {...(outcome ? { helperText: t(`coverageDecision.effect.${outcome}`) } : {})}
        options={coverageOutcomes.map((o) => ({ id: o, label: t(`codes.coverageOutcome.${o}`) }))}
        value={outcome}
        onChange={(v) => {
          setOutcome(v as Outcome | null);
          setReason(null);
        }}
        errorMessage={tried && !outcome ? t('coverageDecision.errors.outcome') : undefined}
      />
      <Select
        label={t('coverageDecision.reason')}
        isRequired
        isDisabled={!outcome}
        options={(outcome ? coverageReasons[outcome] : []).map((r) => ({
          id: r,
          label: t(`codes.coverageReason.${r}`),
        }))}
        value={reason}
        onChange={setReason}
        errorMessage={tried && outcome && !reason ? t('coverageDecision.errors.reason') : undefined}
      />
      <TextField
        label={t('coverageDecision.comment')}
        helperText={t('coverageDecision.commentHelp')}
        value={comment}
        onChange={setComment}
      />
    </ActionDialog>
  );
}
