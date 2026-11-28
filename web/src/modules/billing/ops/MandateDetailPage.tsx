import { parseDate, today } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  DatePicker,
  Dialog,
  KeyValueList,
  Select,
  TextField,
  announce,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { InstrumentSection } from './InstrumentSection';
import {
  useAmendMandate,
  useCancelMandate,
  useInstruments,
  useMandate,
  useSignMandate,
  type MandateView,
} from './mandateApi';
import { MandatePill } from './MandatesPage';

function SignForm({ mandate }: { mandate: MandateView }) {
  const { t } = useTranslation('billing');
  const key = useIdempotencyKey();
  const [evidence, setEvidence] = useState('');
  const [date, setDate] = useState(today('Europe/Athens').toString());
  const [submitted, setSubmitted] = useState(false);
  const sign = useSignMandate(() => {
    key.release();
    announce(t('mandates.sign.done'));
  });
  const invalid = evidence.trim() === '';
  return (
    <form
      noValidate
      className={styles.stack}
      aria-label={t('mandates.sign.title')}
      onSubmit={(event) => {
        event.preventDefault();
        setSubmitted(true);
        if (invalid) return;
        const request = {
          mandateId: mandate.mandateId,
          signatureEvidenceId: evidence.trim(),
          signatureDate: date,
        };
        sign.mutate({ request, key: key.keyFor(request) });
      }}
    >
      <p className={styles.muted}>{t('mandates.sign.hint')}</p>
      <div className={styles.grid}>
        <TextField
          label={t('mandates.sign.evidence')}
          isRequired
          maxLength={100}
          value={evidence}
          onChange={setEvidence}
          {...(submitted && invalid ? { errorMessage: t('mandates.sign.evidenceRequired') } : {})}
        />
        <DatePicker
          label={t('mandates.sign.date')}
          value={parseDate(date)}
          onChange={(v) => {
            if (v) setDate(v.toString());
          }}
        />
      </div>
      {sign.isError ? <ProblemBanner error={sign.error} title={t('mandates.sign.failed')} /> : null}
      <div className={styles.actions}>
        <Button type="submit" variant="primary" isLoading={sign.isPending}>
          {t('mandates.sign.submit')}
        </Button>
      </div>
    </form>
  );
}

function AmendForm({ mandate }: { mandate: MandateView }) {
  const { t } = useTranslation('billing');
  const key = useIdempotencyKey();
  const instruments = useInstruments(mandate.payerPartyId);
  const [instrumentId, setInstrumentId] = useState<string | null>(null);
  const [evidence, setEvidence] = useState('');
  const [submitted, setSubmitted] = useState(false);
  const amend = useAmendMandate(() => {
    key.release();
    setEvidence('');
    setInstrumentId(null);
    setSubmitted(false);
    announce(t('mandates.amend.done'));
  });
  const options = (instruments.data?.items ?? [])
    .filter(
      (i) => i.instrument.status === 'ACTIVE' && i.instrument.instrumentId !== mandate.instrumentId,
    )
    .map((i) => ({
      id: i.instrument.instrumentId,
      label: `${i.instrument.maskedIban} · ${i.instrument.holder}`,
    }));
  const invalid = !instrumentId || evidence.trim() === '';
  return (
    <form
      noValidate
      className={styles.stack}
      aria-label={t('mandates.amend.title')}
      onSubmit={(event) => {
        event.preventDefault();
        setSubmitted(true);
        if (invalid || !instrumentId) return;
        const request = {
          mandateId: mandate.mandateId,
          instrumentId,
          signatureEvidenceId: evidence.trim(),
        };
        amend.mutate({ request, key: key.keyFor(request) });
      }}
    >
      <p className={styles.muted}>{t('mandates.amend.hint')}</p>
      <div className={styles.grid}>
        <Select
          label={t('mandates.amend.instrument')}
          isRequired
          options={options}
          value={instrumentId}
          onChange={setInstrumentId}
          {...(submitted && !instrumentId
            ? { errorMessage: t('mandates.amend.instrumentRequired') }
            : {})}
        />
        <TextField
          label={t('mandates.sign.evidence')}
          isRequired
          maxLength={100}
          value={evidence}
          onChange={setEvidence}
          {...(submitted && evidence.trim() === ''
            ? { errorMessage: t('mandates.sign.evidenceRequired') }
            : {})}
        />
      </div>
      {amend.isError ? (
        <ProblemBanner error={amend.error} title={t('mandates.amend.failed')} />
      ) : null}
      <div className={styles.actions}>
        <Button type="submit" variant="secondary" isLoading={amend.isPending}>
          {t('mandates.amend.submit')}
        </Button>
      </div>
    </form>
  );
}

function CancelSection({ mandate }: { mandate: MandateView }) {
  const { t } = useTranslation('billing');
  const key = useIdempotencyKey();
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState('');
  const cancel = useCancelMandate(() => {
    key.release();
    announce(t('mandates.cancel.done'));
  });
  const request = {
    mandateId: mandate.mandateId,
    ...(reason.trim() ? { reason: reason.trim() } : {}),
  };
  return (
    <div className={styles.stack}>
      <p className={styles.muted}>{t('mandates.cancel.hint')}</p>
      <TextField
        label={t('mandates.cancel.reason')}
        maxLength={200}
        value={reason}
        onChange={setReason}
      />
      <div className={styles.actions}>
        <Button
          variant="danger"
          onPress={() => {
            setOpen(true);
          }}
        >
          {t('mandates.cancel.submit')}
        </Button>
      </div>
      <Dialog
        title={t('mandates.cancel.confirmTitle')}
        tone="danger"
        isOpen={open}
        onOpenChange={setOpen}
        primaryAction={{
          label: t('mandates.cancel.confirm'),
          variant: 'danger',
          onAction: () => cancel.mutateAsync({ request, key: key.keyFor(request) }),
        }}
      >
        <p>{t('mandates.cancel.confirmBody', { reference: mandate.mandateReference })}</p>
        {cancel.isError ? (
          <ProblemBanner error={cancel.error} title={t('mandates.cancel.failed')} />
        ) : null}
      </Dialog>
    </div>
  );
}

function MandateDetails({ mandate }: { mandate: MandateView }) {
  const { t } = useTranslation('billing');
  const fmt = useFormat();
  return (
    <div className={styles.page}>
      <PageHeader
        overline={t('mandates.title')}
        title={t('mandates.detail.title')}
        recordId={mandate.mandateReference}
        subtitle={<MandatePill status={mandate.status} />}
        facts={[
          { id: 'iban', label: t('mandates.columns.iban'), value: mandate.maskedIban ?? '—' },
          { id: 'seq', label: t('mandates.columns.sequence'), value: mandate.sequenceType },
          {
            id: 'signed',
            label: t('mandates.columns.signed'),
            value: fmt.date(mandate.signatureDate),
          },
        ]}
        actions={
          <>
            <LinkButton variant="secondary" to={`/billing/accounts/${mandate.billingAccountId}`}>
              {t('mandates.detail.account')}
            </LinkButton>
            <LinkButton variant="secondary" to="/billing/mandates">
              {t('mandates.detail.back')}
            </LinkButton>
          </>
        }
      />
      {mandate.status === 'DRAFT' ? (
        <Banner variant="info" live="none" title={t('mandates.detail.draftNote')} />
      ) : null}
      <Section title={t('mandates.detail.facts')} family="brand">
        <KeyValueList
          aria-label={t('mandates.detail.facts')}
          items={[
            { id: 'ref', label: t('mandates.columns.reference'), value: mandate.mandateReference },
            { id: 'iban', label: t('mandates.columns.iban'), value: mandate.maskedIban ?? '—' },
            {
              id: 'seq',
              label: t('mandates.columns.sequence'),
              value: `${mandate.sequenceType} · ${t(`mandates.sequence.${mandate.sequenceType}`)}`,
            },
            {
              id: 'used',
              label: t('mandates.columns.firstUsed'),
              value: mandate.firstUsedAt
                ? fmt.dateTime(mandate.firstUsedAt)
                : t('mandates.notUsed'),
            },
            {
              id: 'signed',
              label: t('mandates.columns.signed'),
              value: fmt.date(mandate.signatureDate),
            },
            {
              id: 'evidence',
              label: t('mandates.sign.evidence'),
              value: mandate.signatureEvidenceId ?? '—',
            },
            {
              id: 'amend',
              label: t('mandates.detail.amendments'),
              value: String(mandate.amendmentCount),
            },
            {
              id: 'origin',
              label: t('mandates.columns.origin'),
              value: t(`mandates.origin.${mandate.origin}`, { defaultValue: mandate.origin }),
            },
          ]}
        />
      </Section>
      {mandate.status === 'DRAFT' ? (
        <Section title={t('mandates.sign.title')} family="ochre">
          <SignForm mandate={mandate} />
        </Section>
      ) : null}
      {mandate.status === 'ACTIVE' ? (
        <>
          <Section title={t('mandates.amend.title')} family="teal">
            <AmendForm mandate={mandate} />
          </Section>
        </>
      ) : null}
      {mandate.status !== 'CANCELLED' ? (
        <Section title={t('mandates.cancel.title')} family="plum">
          <CancelSection mandate={mandate} />
        </Section>
      ) : null}
      <Section title={t('instruments.title')} family="info">
        <InstrumentSection partyId={mandate.payerPartyId} />
      </Section>
    </div>
  );
}

/** One SEPA mandate: facts, lifecycle forms (sign, amend, cancel) and the payer's instruments. */
export function MandateDetailPage() {
  const { mandateId = '' } = useParams();
  const { t } = useTranslation('billing');
  const query = useMandate(mandateId);
  return (
    <QueryView query={query} notFoundMessage={t('mandates.detail.notFound')}>
      {(mandate) => <MandateDetails mandate={mandate} />}
    </QueryView>
  );
}
