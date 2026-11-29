import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Dialog, Select, TextField, toast } from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import styles from '../../staff/staff.module.css';
import {
  declineRenewal,
  forgetScheduledCancellation,
  nonRenew,
  recallScheduledCancellation,
  rescindCancellation,
  type RenewalNonRenewResponse,
} from './api';

const rescindReasons = ['CUSTOMER_REQUEST', 'ENTERED_IN_ERROR', 'OTHER'] as const;
const declineReasons = ['PRICE', 'OTHER_INSURER', 'NO_LONGER_NEEDED', 'OTHER'] as const;
const nonRenewReasons = ['CLAIMS_HISTORY', 'RISK_APPETITE', 'NON_PAYMENT', 'OTHER'] as const;

const isId = (v: string) =>
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(v.trim());

/** Withdraw a scheduled cancellation that has not run yet. The id is the one schedule returned. */
export function RescindDialog({ policyId, onClose }: { policyId: string; onClose: () => void }) {
  const { t } = useTranslation('policy');
  const client = useQueryClient();
  const key = useIdempotencyKey();
  const [jobId, setJobId] = useState(() => recallScheduledCancellation(policyId));
  const [reason, setReason] = useState<string | null>(null);
  const [tried, setTried] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const idBad = !isId(jobId);

  const submit = async () => {
    setTried(true);
    if (idBad || !reason) return;
    setBusy(true);
    setError(null);
    try {
      const request = { policyId, jobId: jobId.trim(), reasonCode: reason };
      await rescindCancellation(request, key.keyFor(request));
      key.release();
      forgetScheduledCancellation(policyId);
      await client.invalidateQueries({ queryKey: ['pol'] });
      toast.success({ title: t('lifecycle.rescind.done') });
      onClose();
    } catch (cause) {
      setError(cause);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog
      isOpen
      title={t('lifecycle.rescind.title')}
      size="md"
      closeOnAction={false}
      isBusy={busy}
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      onCancel={onClose}
      cancelLabel={t('lifecycle.cancel')}
      primaryAction={{
        label: t('lifecycle.rescind.commit'),
        variant: 'primary',
        onAction: () => void submit(),
      }}
    >
      <div className={styles.stack}>
        <p>{t('lifecycle.rescind.lead')}</p>
        <TextField
          label={t('lifecycle.rescind.jobId')}
          helperText={t('lifecycle.rescind.jobIdHelp')}
          isRequired
          value={jobId}
          onChange={setJobId}
          {...(tried && idBad ? { errorMessage: t('lifecycle.rescind.jobIdRequired') } : {})}
        />
        <Select
          label={t('lifecycle.reasonCode')}
          isRequired
          options={rescindReasons.map((r) => ({
            id: r,
            label: t(`lifecycle.rescind.reasons.${r}`),
          }))}
          value={reason}
          onChange={setReason}
          {...(tried && !reason ? { errorMessage: t('lifecycle.reasonRequired') } : {})}
        />
        {error ? <ProblemBanner error={error} title={t('lifecycle.rescind.failed')} /> : null}
      </div>
    </Dialog>
  );
}

/** The customer declines an offered renewal (pol.Renewal.decline). The renewal job must exist; declining after acceptance is refused. */
export function DeclineDialog({
  jobId,
  termId,
  onClose,
  onDone,
}: {
  jobId: string;
  termId: string;
  onClose: () => void;
  onDone: () => void;
}) {
  const { t } = useTranslation('policy');
  const key = useIdempotencyKey();
  const [reason, setReason] = useState<string | null>(null);
  const [evidence, setEvidence] = useState('');
  const [tried, setTried] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [declinedAt] = useState(() => new Date().toISOString().replace(/\.\d{3}Z$/, 'Z'));

  const submit = async () => {
    setTried(true);
    if (!reason) return;
    setBusy(true);
    setError(null);
    try {
      const request = {
        jobId,
        termId,
        reasonCode: reason,
        declinedAt,
        ...(evidence.trim() ? { evidence: evidence.trim() } : {}),
      };
      await declineRenewal(request, key.keyFor(request));
      key.release();
      toast.success({ title: t('lifecycle.decline.done') });
      onDone();
    } catch (cause) {
      setError(cause);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog
      isOpen
      title={t('lifecycle.decline.title')}
      size="md"
      tone="warning"
      closeOnAction={false}
      isBusy={busy}
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      onCancel={onClose}
      cancelLabel={t('lifecycle.cancel')}
      primaryAction={{
        label: t('lifecycle.decline.commit'),
        variant: 'primary',
        onAction: () => void submit(),
      }}
    >
      <div className={styles.stack}>
        <p>{t('lifecycle.decline.lead')}</p>
        <Select
          label={t('lifecycle.reasonCode')}
          isRequired
          options={declineReasons.map((r) => ({
            id: r,
            label: t(`lifecycle.decline.reasons.${r}`),
          }))}
          value={reason}
          onChange={setReason}
          {...(tried && !reason ? { errorMessage: t('lifecycle.reasonRequired') } : {})}
        />
        <TextField
          label={t('lifecycle.decline.evidence')}
          helperText={t('lifecycle.evidenceHelp')}
          value={evidence}
          onChange={setEvidence}
        />
        {error ? <ProblemBanner error={error} title={t('lifecycle.decline.failed')} /> : null}
      </div>
    </Dialog>
  );
}

/** The insurer does not renew the term (pol.Renewal.nonRenew): a statutory notice is requested; the reason is required. */
export function NonRenewDialog({
  termId,
  onClose,
  onDone,
}: {
  termId: string;
  onClose: () => void;
  onDone: (response: RenewalNonRenewResponse) => void;
}) {
  const { t } = useTranslation('policy');
  const key = useIdempotencyKey();
  const [reason, setReason] = useState<string | null>(null);
  const [text, setText] = useState('');
  const [tried, setTried] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);

  const submit = async () => {
    setTried(true);
    if (!reason) return;
    setBusy(true);
    setError(null);
    try {
      const request = { termId, reasonCode: reason, ...(text.trim() ? { text: text.trim() } : {}) };
      const response = await nonRenew(request, key.keyFor(request));
      key.release();
      toast.success({ title: t('lifecycle.nonRenew.done') });
      onDone(response);
    } catch (cause) {
      setError(cause);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog
      isOpen
      title={t('lifecycle.nonRenew.title')}
      size="md"
      tone="danger"
      closeOnAction={false}
      isBusy={busy}
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      onCancel={onClose}
      cancelLabel={t('lifecycle.cancel')}
      primaryAction={{
        label: t('lifecycle.nonRenew.commit'),
        variant: 'danger',
        onAction: () => void submit(),
      }}
    >
      <div className={styles.stack}>
        <p>{t('lifecycle.nonRenew.lead')}</p>
        <Select
          label={t('lifecycle.reasonCode')}
          isRequired
          options={nonRenewReasons.map((r) => ({
            id: r,
            label: t(`lifecycle.nonRenew.reasons.${r}`),
          }))}
          value={reason}
          onChange={setReason}
          {...(tried && !reason ? { errorMessage: t('lifecycle.reasonRequired') } : {})}
        />
        <TextField
          label={t('lifecycle.nonRenew.text')}
          helperText={t('lifecycle.nonRenew.textHelp')}
          value={text}
          onChange={setText}
        />
        {error ? <ProblemBanner error={error} title={t('lifecycle.nonRenew.failed')} /> : null}
      </div>
    </Dialog>
  );
}
