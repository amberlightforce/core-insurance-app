import { parseDate } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import type { ClaimPayeeAccountView, ClaimView, ExposureView } from '../../../api/types';
import { CurrencyField, DatePicker, Select, TextField, announce } from '../../../design-system';
import { compareMoney } from '../../../format';
import { athensToday } from '../../quote/time';
import { ActionDialog } from '../ActionDialog';
import { usePayeeAccounts } from '../api';
import { athensInstant, timePattern } from '../time';
import {
  useIssueOffer,
  useRecordAcceptance,
  useRecordRepairAgreement,
  type StatutoryOfferView,
} from './api';

const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** clm.StatutoryOffer.issue: a reasoned offer (with an amount) or a reasoned reply, at its proven delivery. */
export function IssueOfferDialog({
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
  const mutation = useIssueOffer(claim.summary.claimId);
  const [kind, setKind] = useState<'REASONED_OFFER' | 'REASONED_REPLY'>('REASONED_OFFER');
  const [amount, setAmount] = useState<string | null>(null);
  const [content, setContent] = useState('');
  const [date, setDate] = useState(athensToday());
  const [time, setTime] = useState('09:00');
  const [evidence, setEvidence] = useState('');
  const [language, setLanguage] = useState<'el' | 'en'>('el');
  const [tried, setTried] = useState(false);
  const isOffer = kind === 'REASONED_OFFER';
  const amountOk = !isOffer || (amount !== null && compareMoney(amount, '0.00') > 0);
  const evidenceOk = uuidPattern.test(evidence.trim());
  const timeOk = timePattern.test(time);

  const submit = async () => {
    setTried(true);
    if (!amountOk || !content.trim() || !date || !timeOk || !evidenceOk) return;
    const request = {
      exposureId: exposure.exposureId,
      kind,
      ...(isOffer && amount ? { amount: { amount, currency: 'EUR' } } : {}),
      content: content.trim(),
      deliveredAt: athensInstant(date, time),
      deliveryEvidenceId: evidence.trim(),
      language,
    };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('mtpl.issue.done', { number: exposure.exposureNumber }));
      onClose();
    } catch {
      // The refusal (delivery, state, unconfirmed clocks in Production) is shown in the dialog.
    }
  };

  return (
    <ActionDialog
      title={t('mtpl.issue.title')}
      lead={t('mtpl.issue.lead', { number: exposure.exposureNumber })}
      submitLabel={t('mtpl.issue.submit')}
      failedTitle={t('mtpl.issue.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <Select
        label={t('mtpl.issue.kind')}
        isRequired
        options={(['REASONED_OFFER', 'REASONED_REPLY'] as const).map((k) => ({
          id: k,
          label: t(`mtpl.offerKind.${k}`),
        }))}
        value={kind}
        onChange={(v) => {
          setKind(v === 'REASONED_REPLY' ? 'REASONED_REPLY' : 'REASONED_OFFER');
        }}
      />
      {isOffer ? (
        <CurrencyField
          label={t('mtpl.issue.amount')}
          isRequired
          name="offer-amount"
          value={amount}
          onChange={setAmount}
          {...(tried && !amountOk ? { errorMessage: t('mtpl.issue.errors.amount') } : {})}
        />
      ) : null}
      <TextField
        label={t('mtpl.issue.content')}
        helperText={t('mtpl.issue.contentHelp')}
        multiline
        isRequired
        maxLength={4000}
        value={content}
        onChange={setContent}
        {...(tried && !content.trim() ? { errorMessage: t('mtpl.issue.errors.content') } : {})}
      />
      <DatePicker
        label={t('mtpl.issue.deliveredOn')}
        isRequired
        value={date ? parseDate(date) : null}
        onChange={(v) => {
          setDate(v ? v.toString() : '');
        }}
        {...(tried && !date ? { errorMessage: t('mtpl.issue.errors.date') } : {})}
      />
      <TextField
        label={t('mtpl.issue.deliveredAt')}
        isRequired
        value={time}
        onChange={setTime}
        {...(tried && !timeOk ? { errorMessage: t('mtpl.issue.errors.time') } : {})}
      />
      <TextField
        label={t('mtpl.issue.evidence')}
        helperText={t('mtpl.issue.evidenceHelp')}
        isRequired
        spellCheck={false}
        value={evidence}
        onChange={setEvidence}
        {...(tried && !evidenceOk ? { errorMessage: t('mtpl.issue.errors.evidence') } : {})}
      />
      <Select
        label={t('mtpl.issue.language')}
        options={[
          { id: 'el', label: 'Ελληνικά' },
          { id: 'en', label: 'English' },
        ]}
        value={language}
        onChange={(v) => {
          setLanguage(v === 'en' ? 'en' : 'el');
        }}
      />
    </ActionDialog>
  );
}

/** clm.StatutoryOffer.recordAcceptance: the claimant accepted; releases exactly one Draft payment set. */
export function AcceptOfferDialog({
  claimId,
  offer,
  onClose,
}: {
  claimId: string;
  offer: StatutoryOfferView;
  onClose: () => void;
}) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useRecordAcceptance(claimId);
  const accounts = usePayeeAccounts(claimId);
  const items = (accounts.data?.items ?? []) as ClaimPayeeAccountView[];
  const [account, setAccount] = useState<string | null>(null);
  const [tried, setTried] = useState(false);

  const submit = async () => {
    setTried(true);
    const picked = items.find((a) => a.payeeAccountId === account);
    if (!picked) return;
    const request = {
      offerId: offer.offerId,
      payeePartyId: picked.partyId,
      payeeAccountId: picked.payeeAccountId,
    };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('mtpl.accept.done'));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };

  return (
    <ActionDialog
      title={t('mtpl.accept.title')}
      lead={t('mtpl.accept.lead')}
      submitLabel={t('mtpl.accept.submit')}
      failedTitle={t('mtpl.accept.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      {accounts.isSuccess && items.length === 0 ? (
        <p role="note">{t('mtpl.accept.noAccount')}</p>
      ) : (
        <Select
          label={t('mtpl.accept.account')}
          isRequired
          helperText={t('mtpl.accept.accountHelp')}
          options={items.map((a) => ({
            id: a.payeeAccountId,
            label: `${a.maskedIban} · ${a.verificationStatus}`,
          }))}
          value={account}
          onChange={setAccount}
          errorMessage={tried && !account ? t('mtpl.accept.errors.account') : undefined}
        />
      )}
    </ActionDialog>
  );
}

/** clm.StatutoryOffer.recordRepairAgreement: repair in kind instead of payment (the repair clock starts). */
export function RepairAgreementDialog({
  claimId,
  offer,
  onClose,
}: {
  claimId: string;
  offer: StatutoryOfferView;
  onClose: () => void;
}) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useRecordRepairAgreement(claimId);

  const submit = async () => {
    const request = { offerId: offer.offerId };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('mtpl.repair.done'));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };

  return (
    <ActionDialog
      title={t('mtpl.repair.title')}
      lead={t('mtpl.repair.lead')}
      submitLabel={t('mtpl.repair.submit')}
      failedTitle={t('mtpl.repair.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    />
  );
}
