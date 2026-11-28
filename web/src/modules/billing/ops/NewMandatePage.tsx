import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Banner, Button, KeyValueList, Select, TextField } from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import styles from '../../staff/staff.module.css';
import { useAccountLookup } from './api';
import { AddInstrumentForm } from './InstrumentSection';
import { useCreateMandate, useInstruments } from './mandateApi';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** New SEPA mandate (bil.Mandate.create): pick the billing account, the payer's instrument (or add one), create the draft. */
export function NewMandatePage() {
  const { t } = useTranslation('billing');
  const navigate = useNavigate();
  const key = useIdempotencyKey();
  const [accountId, setAccountId] = useState('');
  const [instrumentId, setInstrumentId] = useState<string | null>(null);
  const id = accountId.trim();
  const account = useAccountLookup(uuid.test(id) ? id : null);
  const partyId = account.data?.payerPartyId ?? null;
  const instruments = useInstruments(partyId);
  const create = useCreateMandate((response) => {
    key.release();
    void navigate(`/billing/mandates/${response.mandate.mandateId}`);
  });

  const options = (instruments.data?.items ?? [])
    .filter((i) => i.instrument.status === 'ACTIVE')
    .map((i) => ({
      id: i.instrument.instrumentId,
      label: `${i.instrument.maskedIban} · ${i.instrument.holder}`,
    }));

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('mandates.create.title')}
        description={t('mandates.create.subtitle')}
        actions={
          <LinkButton variant="secondary" to="/billing/mandates">
            {t('mandates.detail.back')}
          </LinkButton>
        }
      />
      <Section title={t('mandates.create.account')} family="brand">
        <TextField
          label={t('mandates.create.accountId')}
          helperText={t('mandates.create.accountHint')}
          value={accountId}
          onChange={(v) => {
            setAccountId(v);
            setInstrumentId(null);
          }}
          {...(id !== '' && !uuid.test(id)
            ? { errorMessage: t('mandates.create.accountInvalid') }
            : {})}
        />
        {account.isError ? (
          <ProblemBanner error={account.error} title={t('mandates.create.accountMissing')} />
        ) : null}
        {account.data ? (
          <KeyValueList
            aria-label={t('mandates.create.account')}
            items={[
              {
                id: 'number',
                label: t('mandates.create.accountNumber'),
                value: account.data.accountNumber,
              },
              {
                id: 'status',
                label: t('mandates.columns.status'),
                value: t(`account.status.${account.data.status}`),
              },
            ]}
          />
        ) : null}
      </Section>
      {partyId ? (
        <>
          <Section title={t('mandates.create.instrument')} family="teal">
            {options.length === 0 ? (
              <Banner variant="info" live="none" title={t('mandates.create.noInstrument')} />
            ) : (
              <Select
                label={t('mandates.create.pick')}
                options={options}
                value={instrumentId}
                onChange={setInstrumentId}
              />
            )}
            <AddInstrumentForm partyId={partyId} onAdded={setInstrumentId} />
          </Section>
          <div className={styles.actions}>
            {create.isError ? (
              <ProblemBanner error={create.error} title={t('mandates.create.failed')} />
            ) : null}
            <Button
              variant="primary"
              isDisabled={!instrumentId}
              isLoading={create.isPending}
              onPress={() => {
                if (!instrumentId) return;
                const request = { billingAccountId: id, instrumentId };
                create.mutate({ request, key: key.keyFor(request) });
              }}
            >
              {t('mandates.create.submit')}
            </Button>
          </div>
        </>
      ) : null}
    </div>
  );
}
