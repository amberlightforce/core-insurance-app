import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Banner, Button, useRegionFormat } from '../../../design-system';
import { formatDateTime } from '../../../format';
import { problemOf } from '../../staff/problem';
import { lockReview, releaseReview, type ReferralState } from '../api';
import { BreakLockDialog } from './ReferralDialogs';
import styles from './Workbench.module.css';

export interface ReviewLockBannerProps {
  jobRef: string;
  /** Another underwriter holds the lock (the server's decidability reason LOCKED_BY_OTHER). */
  lockedByOther: boolean;
  /** The referral can be reviewed at all (an Open issue waits). */
  reviewable: boolean;
  isManager: boolean;
  /** The last referral state a lock command answered; null while only the preview is known. */
  state: ReferralState | null;
  onState: (state: ReferralState | null) => void;
  onChanged: () => void;
}

/**
 * The soft review lock of a referral (BO-UW-05): take it so two underwriters do not decide the same referral, give it
 * back, or (a manager) break another underwriter's with a reason. The lock is a lease the server expires; a refusal
 * names the holder and the time in the server's own words.
 */
export function ReviewLockBanner(props: ReviewLockBannerProps) {
  const { t } = useTranslation('underwriting');
  const region = useRegionFormat();
  const { keyFor, release } = useIdempotencyKey();
  const [breaking, setBreaking] = useState(false);
  const lock = props.state?.lock ?? null;

  const take = useMutation({
    mutationFn: () => lockReview(props.jobRef, keyFor({ lock: props.jobRef })),
    onSuccess: ({ referral }) => {
      release();
      props.onState(referral);
      props.onChanged();
    },
  });
  const give = useMutation({
    mutationFn: () => releaseReview({ jobRef: props.jobRef }, keyFor({ release: props.jobRef })),
    onSuccess: ({ referral }) => {
      release();
      props.onState(referral);
      props.onChanged();
    },
  });

  if (!props.reviewable) return null;

  const refusal = take.isError ? problemOf(take.error) : null;

  if (lock?.heldByMe) {
    return (
      <div className={styles.lockRow}>
        <Banner
          variant="success"
          live="none"
          layout="inline"
          title={t('lock.mine', { time: formatDateTime(lock.expiresAt, region) })}
          actions={
            <Button
              variant="ghost"
              size="sm"
              isLoading={give.isPending}
              onPress={() => {
                give.mutate();
              }}
            >
              {t('lock.release')}
            </Button>
          }
        />
      </div>
    );
  }

  if (props.lockedByOther || (lock && !lock.heldByMe)) {
    return (
      <div className={styles.lockRow}>
        <Banner
          variant="warning"
          live="none"
          layout="inline"
          title={
            lock
              ? t('lock.other', { name: lock.owner, time: formatDateTime(lock.expiresAt, region) })
              : t('lock.otherUnknown')
          }
          actions={
            props.isManager ? (
              <Button
                variant="ghost"
                size="sm"
                onPress={() => {
                  setBreaking(true);
                }}
              >
                {t('lock.break')}
              </Button>
            ) : undefined
          }
        >
          <p>{t('lock.otherBody')}</p>
        </Banner>
        {breaking ? (
          <BreakLockDialog
            jobRef={props.jobRef}
            recordVersion={props.state?.recordVersion}
            onClose={() => {
              setBreaking(false);
            }}
            onDone={(state) => {
              props.onState(state);
              props.onChanged();
            }}
          />
        ) : null}
      </div>
    );
  }

  return (
    <div className={styles.lockRow}>
      <Banner
        variant="info"
        live="none"
        layout="inline"
        title={t('lock.none')}
        actions={
          <Button
            variant="secondary"
            size="sm"
            isLoading={take.isPending}
            onPress={() => {
              take.mutate();
            }}
          >
            {t('lock.take')}
          </Button>
        }
      >
        <p>{refusal ? (refusal.detail ?? t('lock.failed')) : t('lock.noneBody')}</p>
      </Banner>
    </div>
  );
}
