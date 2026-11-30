import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import type { ClaimView } from '../../../api/types';
import {
  Button,
  KeyValueList,
  Select,
  StatusPill,
  TextField,
  announce,
} from '../../../design-system';
import { Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import styles from '../../staff/staff.module.css';
import { ActionDialog } from '../ActionDialog';
import { useConcludeSiu, useScoreFraud, type FraudScoreResponse } from './api';

const outcomes = ['NO_FRAUD', 'INCONCLUSIVE', 'FRAUD_CONFIRMED'] as const;
const bandSemantic = { LOW: 'success', MEDIUM: 'warning', HIGH: 'error' } as const;

function ConcludeDialog({
  claim,
  score,
  onClose,
}: {
  claim: ClaimView;
  score: FraudScoreResponse;
  onClose: () => void;
}) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const claimId = claim.summary.claimId;
  const mutation = useConcludeSiu(claimId);
  const [outcome, setOutcome] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const submit = async () => {
    setTried(true);
    if (!outcome || !reason.trim() || !score.caseData.siuCaseId) return;
    const request = {
      claimId,
      siuCaseId: score.caseData.siuCaseId,
      expectedRecordVersion: claim.summary.recordVersion,
      outcome: outcome as (typeof outcomes)[number],
      reason: reason.trim(),
    };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('fraud.concluded'));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };
  return (
    <ActionDialog
      title={t('fraud.conclude.title')}
      lead={t('fraud.conclude.lead')}
      submitLabel={t('fraud.conclude.submit')}
      failedTitle={t('fraud.conclude.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <Select
        label={t('fraud.conclude.outcome')}
        isRequired
        options={outcomes.map((o) => ({ id: o, label: t(`fraud.outcomes.${o}`) }))}
        value={outcome}
        onChange={setOutcome}
        {...(tried && !outcome ? { errorMessage: t('fraud.conclude.errors.outcome') } : {})}
      />
      <TextField
        label={t('fraud.conclude.reason')}
        multiline
        isRequired
        maxLength={2000}
        value={reason}
        onChange={setReason}
        {...(tried && !reason.trim() ? { errorMessage: t('fraud.conclude.errors.reason') } : {})}
      />
    </ActionDialog>
  );
}

/** Fraud screening and SIU panel: scoring is an explicit press (it can open a case and hold payments). */
export function FraudPanel({ claim }: { claim: ClaimView }) {
  const { t } = useTranslation('claims');
  const claimId = claim.summary.claimId;
  const { keyFor, release } = useIdempotencyKey();
  const score = useScoreFraud(claimId);
  const [concluding, setConcluding] = useState(false);
  const result = score.data;

  return (
    <Section
      title={t('fraud.title')}
      meta={t('fraud.meta')}
      actions={
        claim.summary.status === 'OPEN' ? (
          <Button
            size="sm"
            variant="secondary"
            isLoading={score.isPending}
            onPress={() => {
              score.mutate({ key: keyFor({ claimId, at: 'score' }) }, { onSuccess: release });
            }}
          >
            {t(result ? 'fraud.rescore' : 'fraud.score')}
          </Button>
        ) : null
      }
    >
      <div className={styles.stack}>
        {score.isError ? <ProblemBanner error={score.error} title={t('fraud.failed')} /> : null}
        {result ? (
          <>
            <KeyValueList
              items={[
                {
                  id: 'band',
                  label: t('fraud.band'),
                  value: (
                    <StatusPill
                      semantic={bandSemantic[result.band]}
                      text={t(`fraud.bands.${result.band}`)}
                    />
                  ),
                },
                {
                  id: 'score',
                  label: t('fraud.scoreLabel'),
                  value: t('fraud.scoreOf', { score: result.score, threshold: result.threshold }),
                },
                {
                  id: 'hold',
                  label: t('fraud.hold'),
                  value: result.caseData.siuHold ? t('fraud.holdOn') : t('fraud.holdOff'),
                },
              ]}
            />
            {result.indicators.length > 0 ? (
              <ul aria-label={t('fraud.indicators')}>
                {result.indicators.map((i) => (
                  <li key={i.code}>
                    <strong>{i.code}</strong> · {i.weight}
                  </li>
                ))}
              </ul>
            ) : (
              <p className={styles.muted}>{t('fraud.noIndicators')}</p>
            )}
            {result.caseData.siuHold && result.caseData.siuCaseId ? (
              <div>
                <Button
                  size="sm"
                  onPress={() => {
                    setConcluding(true);
                  }}
                >
                  {t('fraud.conclude.action')}
                </Button>
              </div>
            ) : null}
          </>
        ) : (
          <p className={styles.muted}>{t('fraud.intro')}</p>
        )}
      </div>
      {concluding && result ? (
        <ConcludeDialog
          claim={claim}
          score={result}
          onClose={() => {
            setConcluding(false);
          }}
        />
      ) : null}
    </Section>
  );
}
