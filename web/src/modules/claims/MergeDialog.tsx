import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import type { ClaimSearchItem, ClaimSummary, ClaimView } from '../../api/types';
import { Button, Select, TextField, announce } from '../../design-system';
import { ProblemBanner } from '../staff/ProblemBanner';
import styles from '../staff/staff.module.css';
import { ActionDialog } from './ActionDialog';
import { searchClaims, useMergeClaim } from './api';
import { mergeReasons } from './codes';

/**
 * Merge a duplicate into this claim (clm.Claim.merge): the duplicate is found by its claim number, closes with
 * outcome DUPLICATE and keeps its number. The server refuses when the duplicate carries money (shown in place).
 */
export function MergeDialog({ claim, onClose }: { claim: ClaimView; onClose: () => void }) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const [number, setNumber] = useState('');
  const [duplicate, setDuplicate] = useState<ClaimSummary | null | 'none'>(null);
  const [reason, setReason] = useState<string | null>(null);
  const [tried, setTried] = useState(false);
  const merge = useMergeClaim(claim.summary.claimId);
  const find = useMutation({
    mutationFn: (claimNumber: string) => searchClaims({ claimNumber }),
    onSuccess: (page) => {
      const hit = ((page.items ?? []) as ClaimSearchItem[]).find(
        (i) => i.claim.claimId !== claim.summary.claimId,
      );
      setDuplicate(hit?.claim ?? 'none');
    },
  });
  const picked = duplicate && duplicate !== 'none' ? duplicate : null;

  const submit = async () => {
    setTried(true);
    if (!picked || !reason) return;
    const request = {
      survivorClaimId: claim.summary.claimId,
      duplicateClaimId: picked.claimId,
      expectedRecordVersion: claim.summary.recordVersion,
      reasonCode: reason,
    };
    try {
      await merge.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('merge.done', { number: picked.claimNumber }));
      onClose();
    } catch {
      // Shown in the dialog; the input is kept for the retry.
    }
  };

  return (
    <ActionDialog
      title={t('merge.title')}
      lead={t('merge.lead', { number: claim.summary.claimNumber })}
      submitLabel={t('merge.submit')}
      failedTitle={t('merge.failed')}
      tone="warning"
      isBusy={merge.isPending}
      error={merge.isError ? merge.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <div className={styles.row}>
        <TextField
          label={t('merge.number')}
          helperText={t('merge.numberHelp')}
          mono
          isRequired
          value={number}
          onChange={(v) => {
            setNumber(v);
            setDuplicate(null);
          }}
          errorMessage={
            duplicate === 'none'
              ? t('merge.notFound')
              : tried && !picked
                ? t('merge.errors.pick')
                : undefined
          }
        />
        <Button
          variant="secondary"
          isLoading={find.isPending}
          onPress={() => {
            if (number.trim()) find.mutate(number.trim());
          }}
        >
          {t('merge.find')}
        </Button>
      </div>
      {find.isError ? <ProblemBanner error={find.error} title={t('merge.searchFailed')} /> : null}
      {picked ? (
        <p role="status">
          {t('merge.picked', { number: picked.claimNumber, policy: picked.policyNumber })}
        </p>
      ) : null}
      <Select
        label={t('merge.reason')}
        isRequired
        options={mergeReasons.map((r) => ({ id: r, label: t(`codes.mergeReason.${r}`) }))}
        value={reason}
        onChange={setReason}
        errorMessage={tried && !reason ? t('merge.errors.reason') : undefined}
      />
    </ActionDialog>
  );
}
