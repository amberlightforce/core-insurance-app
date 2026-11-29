import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Select, TextField, announce, toast } from '../../../design-system';
import { UwActionDialog } from '../workbench/UwActionDialog';
import {
  approveRuleSet,
  ruleSetKeys,
  scheduleRuleSet,
  submitRuleSet,
  type RuleSetReleaseResponse,
} from './api';

export interface ReleaseDialogProps {
  code: string;
  version: string;
  onClose: () => void;
}

/** Runs a release command; a refusal (maker is not checker, authority, window) stays in the dialog as the server's problem. */
function useRelease<Body>(
  run: (body: Body, key: string) => Promise<RuleSetReleaseResponse>,
  doneKey: string,
  onClose: () => void,
) {
  const { t } = useTranslation('underwriting');
  const client = useQueryClient();
  const { keyFor, release } = useIdempotencyKey();
  return useMutation({
    mutationFn: (body: Body) => run(body, keyFor(body)),
    onSuccess: async () => {
      release();
      await client.invalidateQueries({ queryKey: ruleSetKeys.all });
      announce(t(doneKey));
      toast.success({ title: t(doneKey) });
      onClose();
    },
  });
}

/** uw.RuleSet.submit: a Draft that validates goes to the maker-checker approval. */
export function SubmitDialog({ code, version, onClose }: ReleaseDialogProps) {
  const { t } = useTranslation('underwriting');
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = useRelease(submitRuleSet, 'rules.release.submit.done', onClose);
  return (
    <UwActionDialog
      title={t('rules.release.submit.title', { code, version })}
      lead={t('rules.release.submit.lead')}
      submitLabel={t('rules.release.submit.submit')}
      failedTitle={t('rules.release.submit.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => {
        setTried(true);
        if (reason.trim() === '') return;
        mutation.mutate({ ruleSetCode: code, version, reason: reason.trim() });
      }}
      onClose={onClose}
    >
      <TextField
        label={t('rules.release.reason')}
        multiline
        minRows={3}
        isRequired
        autoFocus
        value={reason}
        onChange={setReason}
        errorMessage={tried && reason.trim() === '' ? t('rules.release.reasonRequired') : undefined}
      />
    </UwActionDialog>
  );
}

/** uw.RuleSet.approve: the checker approves or rejects; the submitter is refused by the server whatever their roles. */
export function DecideDialog({ code, version, onClose }: ReleaseDialogProps) {
  const { t } = useTranslation('underwriting');
  const [decision, setDecision] = useState<'Approve' | 'Reject'>('Approve');
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = useRelease(
    approveRuleSet,
    decision === 'Approve' ? 'rules.release.decide.approved' : 'rules.release.decide.rejected',
    onClose,
  );
  const reasonMissing = decision === 'Reject' && reason.trim() === '';
  return (
    <UwActionDialog
      title={t('rules.release.decide.title', { code, version })}
      lead={t('rules.release.decide.lead')}
      submitLabel={t(`rules.release.decide.submit.${decision}`)}
      failedTitle={t('rules.release.decide.failed')}
      tone={decision === 'Reject' ? 'danger' : 'brand'}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => {
        setTried(true);
        if (reasonMissing) return;
        mutation.mutate({ ruleSetCode: code, version, decision, reason: reason.trim() });
      }}
      onClose={onClose}
    >
      <Select
        label={t('rules.release.decide.decision')}
        value={decision}
        onChange={(value) => {
          setDecision(value === 'Reject' ? 'Reject' : 'Approve');
        }}
        options={[
          { id: 'Approve', label: t('rules.release.decide.approve') },
          { id: 'Reject', label: t('rules.release.decide.reject') },
        ]}
      />
      <TextField
        label={t('rules.release.reason')}
        multiline
        minRows={3}
        isRequired={decision === 'Reject'}
        value={reason}
        onChange={setReason}
        errorMessage={tried && reasonMissing ? t('rules.release.reasonRequired') : undefined}
      />
    </UwActionDialog>
  );
}

/** uw.RuleSet.schedule: an Approved version becomes Active from a date, never in the past. */
export function ScheduleDialog({ code, version, onClose }: ReleaseDialogProps) {
  const { t } = useTranslation('underwriting');
  const [from, setFrom] = useState(() => new Date().toLocaleDateString('sv-SE'));
  const [tried, setTried] = useState(false);
  const mutation = useRelease(scheduleRuleSet, 'rules.release.schedule.done', onClose);
  const invalid = !/^\d{4}-\d{2}-\d{2}$/.test(from.trim());
  return (
    <UwActionDialog
      title={t('rules.release.schedule.title', { code, version })}
      lead={t('rules.release.schedule.lead')}
      submitLabel={t('rules.release.schedule.submit')}
      failedTitle={t('rules.release.schedule.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => {
        setTried(true);
        if (invalid) return;
        mutation.mutate({ ruleSetCode: code, version, effectiveFrom: from.trim() });
      }}
      onClose={onClose}
    >
      <TextField
        label={t('rules.release.schedule.from')}
        placeholder="2026-12-01"
        isRequired
        autoFocus
        value={from}
        onChange={setFrom}
        helperText={t('rules.release.schedule.help')}
        errorMessage={tried && invalid ? t('rules.release.schedule.invalid') : undefined}
      />
    </UwActionDialog>
  );
}
