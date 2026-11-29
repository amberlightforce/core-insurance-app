import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Select, TextField, announce, toast } from '../../../design-system';
import {
  createDecline,
  referUp,
  releaseReview,
  requestInformation,
  type DeclineCreateRequest,
  type ReferralState,
} from '../api';
import { UwActionDialog } from './UwActionDialog';

/** The reason codes of a manual decline (REQ-UW-005): upper-case codes the refusal register stores. */
const declineReasons = [
  'CLAIMS_HISTORY',
  'VEHICLE_AGE',
  'VEHICLE_VALUE',
  'DRIVER_AGE',
  'RISK_NOT_ACCEPTABLE',
] as const;

export interface DialogBaseProps {
  jobRef: string;
  /** Record version of the referral state when it is known (after a lock), for the stale check. */
  recordVersion?: number | undefined;
  onClose: () => void;
  /** The new referral state a command answered, for the lock banner; the queues are read again by the caller. */
  onDone: (state: ReferralState | null) => void;
}

const versionOf = (recordVersion: number | undefined) =>
  recordVersion !== undefined ? { expectedRecordVersion: recordVersion } : {};

/** A required free-text comment dialog shared by refer-up, request-information and break-lock. */
function CommentDialog(props: {
  kind: 'referUp' | 'requestInfo' | 'breakLock';
  base: DialogBaseProps;
  run: (comment: string, key: string) => Promise<ReferralState | null>;
}) {
  const { t } = useTranslation('underwriting');
  const { keyFor, release } = useIdempotencyKey();
  const [comment, setComment] = useState('');
  const [tried, setTried] = useState(false);
  const { kind, base } = props;
  const mutation = useMutation({
    mutationFn: ({ text, key }: { text: string; key: string }) => props.run(text, key),
    onSuccess: (state) => {
      release();
      announce(t(`referral.${kind}.done`));
      toast.success({ title: t(`referral.${kind}.done`) });
      base.onDone(state);
      base.onClose();
    },
  });
  const submit = () => {
    setTried(true);
    const text = comment.trim();
    if (text === '') return;
    mutation.mutate({ text, key: keyFor({ kind, job: base.jobRef, text }) });
  };
  return (
    <UwActionDialog
      title={t(`referral.${kind}.title`)}
      lead={t(`referral.${kind}.lead`)}
      submitLabel={t(`referral.${kind}.submit`)}
      failedTitle={t(`referral.${kind}.failed`)}
      tone={kind === 'breakLock' ? 'warning' : 'brand'}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={submit}
      onClose={base.onClose}
    >
      <TextField
        label={t(`referral.${kind}.comment`)}
        multiline
        minRows={3}
        isRequired
        autoFocus
        value={comment}
        onChange={setComment}
        errorMessage={tried && comment.trim() === '' ? t('referral.commentRequired') : undefined}
      />
    </UwActionDialog>
  );
}

/** uw.Referral.referUp: send the referral to the higher authority the server names for the first open issue. */
export function ReferUpDialog(props: DialogBaseProps) {
  return (
    <CommentDialog
      kind="referUp"
      base={props}
      run={async (comment, key) =>
        (await referUp({ jobRef: props.jobRef, comment, ...versionOf(props.recordVersion) }, key))
          .referral
      }
    />
  );
}

/** uw.Referral.requestInformation: pauses the SLA clock and raises a work task for the producer or customer. */
export function RequestInformationDialog(props: DialogBaseProps) {
  return (
    <CommentDialog
      kind="requestInfo"
      base={props}
      run={async (comment, key) =>
        (
          await requestInformation(
            { jobRef: props.jobRef, comment, ...versionOf(props.recordVersion) },
            key,
          )
        ).referral
      }
    />
  );
}

/** uw.Review.release with breakLock: a manager takes the review from another underwriter, with a reason. */
export function BreakLockDialog(props: DialogBaseProps) {
  return (
    <CommentDialog
      kind="breakLock"
      base={props}
      run={async (reason, key) =>
        (
          await releaseReview(
            {
              jobRef: props.jobRef,
              breakLock: true,
              reason,
              ...versionOf(props.recordVersion),
            },
            key,
          )
        ).referral
      }
    />
  );
}

/** uw.Decline.create: a manual decline of the quote with a reason code and the wording of the refusal letter. */
export function DeclineDialog(props: DialogBaseProps) {
  const { t } = useTranslation('underwriting');
  const { keyFor, release } = useIdempotencyKey();
  const [reason, setReason] = useState<string | null>(null);
  const [wording, setWording] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = useMutation({
    mutationFn: ({ request, key }: { request: DeclineCreateRequest; key: string }) =>
      createDecline(request, key),
    onSuccess: (response) => {
      release();
      const number = response.decline?.number;
      announce(t('decline.done'));
      toast.success({
        title: t('decline.done'),
        ...(number ? { description: t('decline.doneBody', { number }) } : {}),
      });
      props.onDone(null);
      props.onClose();
    },
  });
  const submit = () => {
    setTried(true);
    if (!reason) return;
    const request: DeclineCreateRequest = {
      jobRef: props.jobRef,
      scope: 'FULL',
      reasons: [reason],
      ...(wording.trim() !== '' ? { wording: wording.trim() } : {}),
    };
    mutation.mutate({ request, key: keyFor(request) });
  };
  return (
    <UwActionDialog
      title={t('decline.title')}
      lead={t('decline.lead')}
      submitLabel={t('decline.submit')}
      failedTitle={t('decline.failed')}
      tone="danger"
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={submit}
      onClose={props.onClose}
    >
      <Select
        label={t('decline.reason')}
        isRequired
        options={declineReasons.map((code) => ({ id: code, label: t(`decline.reasons.${code}`) }))}
        value={reason}
        onChange={setReason}
        errorMessage={tried && !reason ? t('decline.reasonRequired') : undefined}
      />
      <TextField
        label={t('decline.wording')}
        multiline
        minRows={3}
        value={wording}
        onChange={setWording}
        helperText={t('decline.wordingHelp')}
      />
    </UwActionDialog>
  );
}
