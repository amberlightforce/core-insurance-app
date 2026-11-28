import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  EmptyState,
  TextField,
  announce,
  identifierColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import {
  useAddInstrument,
  useInstruments,
  useRemoveInstrument,
  type PaymentInstrumentListItem,
  type VopResult,
} from './mandateApi';

const ibanShape = /^[A-Z]{2}[0-9]{2}[A-Z0-9]{11,30}$/;

/** Add an instrument by IBAN: the IBAN lives in this field only until it is sent, then the field is cleared. */
export function AddInstrumentForm({
  partyId,
  onAdded,
}: {
  partyId: string;
  onAdded?: (instrumentId: string) => void;
}) {
  const { t } = useTranslation('billing');
  const key = useIdempotencyKey();
  const [iban, setIban] = useState('');
  const [holder, setHolder] = useState('');
  const [submitted, setSubmitted] = useState(false);
  const [vop, setVop] = useState<VopResult | null>(null);

  const mutation = useAddInstrument((response) => {
    key.release();
    setIban('');
    setHolder('');
    setSubmitted(false);
    setVop(response.vopResult ?? 'NOT_AVAILABLE');
    announce(t('instruments.added', { iban: response.instrument.maskedIban }));
    onAdded?.(response.instrument.instrumentId);
  });

  const compact = iban.replace(/\s+/g, '').toUpperCase();
  const ibanError =
    submitted && !ibanShape.test(compact) ? t('instruments.errors.iban') : undefined;
  const holderError =
    submitted && holder.trim() === '' ? t('instruments.errors.holder') : undefined;

  const submit = () => {
    setSubmitted(true);
    setVop(null);
    if (!ibanShape.test(compact) || holder.trim() === '') return;
    const request = { partyId, iban: compact, holder: holder.trim() };
    mutation.mutate({ request, key: key.keyFor(request) });
  };

  return (
    <form
      noValidate
      className={styles.stack}
      aria-label={t('instruments.addTitle')}
      onSubmit={(event) => {
        event.preventDefault();
        submit();
      }}
    >
      <div className={styles.grid}>
        <TextField
          label={t('instruments.iban')}
          isRequired
          autoComplete="off"
          maxLength={42}
          value={iban}
          onChange={setIban}
          {...(ibanError ? { errorMessage: ibanError } : {})}
        />
        <TextField
          label={t('instruments.holder')}
          isRequired
          maxLength={140}
          value={holder}
          onChange={setHolder}
          {...(holderError ? { errorMessage: holderError } : {})}
        />
      </div>
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('instruments.failed')} />
      ) : null}
      {vop ? (
        <Banner
          variant={vop === 'MATCH' ? 'success' : 'info'}
          live="status"
          title={t(`instruments.vop.${vop}`)}
        />
      ) : null}
      <div className={styles.actions}>
        <Button type="submit" variant="secondary" isLoading={mutation.isPending}>
          {t('instruments.add')}
        </Button>
      </div>
    </form>
  );
}

/** The payer's instruments (masked IBAN only) with removal and the add form. */
export function InstrumentSection({ partyId }: { partyId: string }) {
  const { t } = useTranslation('billing');
  const query = useInstruments(partyId);
  const key = useIdempotencyKey();
  const remove = useRemoveInstrument(() => {
    key.release();
  });

  const columns: DataColumn<PaymentInstrumentListItem>[] = [
    identifierColumn('iban', t('instruments.columns.iban'), (r) => r.instrument.maskedIban),
    textColumn('holder', t('instruments.columns.holder'), (r) => r.instrument.holder),
    textColumn('status', t('instruments.columns.status'), (r) =>
      t(`instruments.status.${r.instrument.status}`),
    ),
    textColumn('vop', t('instruments.columns.vop'), (r) =>
      r.vopResult ? t(`instruments.vop.${r.vopResult}`) : '—',
    ),
    {
      id: 'actions',
      header: t('instruments.columns.actions'),
      enableSorting: false,
      meta: { label: t('instruments.columns.actions') },
      cell: ({ row }) => {
        const item = row.original.instrument;
        if (item.status !== 'ACTIVE') return null;
        const request = { instrumentId: item.instrumentId };
        return (
          <Button
            variant="danger-ghost"
            size="sm"
            onPress={() => {
              remove.mutate({ request, key: key.keyFor(request) });
            }}
          >
            {t('instruments.remove')}
          </Button>
        );
      },
    },
  ];

  return (
    <div className={styles.stack}>
      <QueryView query={query}>
        {(page) => (
          <SimpleTable<PaymentInstrumentListItem>
            aria-label={t('instruments.title')}
            columns={columns}
            data={page.items}
            getRowId={(r) => r.instrument.instrumentId}
            emptyState={
              <EmptyState
                kind="first-use"
                headingLevel={3}
                headline={t('instruments.emptyTitle')}
                description={t('instruments.emptyBody')}
              />
            }
          />
        )}
      </QueryView>
      {remove.isError ? (
        <ProblemBanner error={remove.error} title={t('instruments.removeFailed')} />
      ) : null}
      <AddInstrumentForm partyId={partyId} />
    </div>
  );
}
