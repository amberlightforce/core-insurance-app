import { parseDate, today } from '@internationalized/date';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  Banner,
  Button,
  DatePicker,
  StatusPill,
  TextField,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import {
  useRunInvariants,
  type InvariantResult,
  type ReconciliationInvariantsResponse,
} from './api';

const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function ResultTable({ results }: { results: readonly InvariantResult[] }) {
  const { t } = useTranslation('billing');
  const columns = useMemo<DataColumn<InvariantResult>[]>(
    () => [
      identifierColumn<InvariantResult>(
        'id',
        t('reconciliation.invariants.id'),
        (r) => r.invariantId,
        { size: 110 },
      ),
      textColumn<InvariantResult>('name', t('reconciliation.invariants.name'), (r) => r.name),
      statusColumn<InvariantResult>(
        'status',
        t('reconciliation.invariants.status'),
        (r) => r.status,
        (r) => (
          <StatusPill
            semantic={r.status === 'PASS' ? 'success' : 'error'}
            text={t(`reconciliation.invariants.statuses.${r.status}`)}
            announceChanges={false}
          />
        ),
        { size: 140 },
      ),
      textColumn<InvariantResult>('breaks', t('reconciliation.invariants.breaks'), (r) =>
        String(r.breakCount),
      ),
      textColumn<InvariantResult>('samples', t('reconciliation.invariants.samples'), (r) =>
        r.samples.join(', '),
      ),
    ],
    [t],
  );
  return (
    <SimpleTable<InvariantResult>
      aria-label={t('reconciliation.invariants.title')}
      columns={columns}
      data={[...results]}
      getRowId={(r) => r.invariantId}
    />
  );
}

/** Sub-ledger invariants INV-01..INV-15 as of a date (read-only), optionally for one billing account. */
export function InvariantsSection() {
  const { t } = useTranslation('billing');
  const fmt = useFormat();
  const [date, setDate] = useState(today('Europe/Athens').toString());
  const [account, setAccount] = useState('');
  const [result, setResult] = useState<ReconciliationInvariantsResponse | null>(null);
  const mutation = useRunInvariants(setResult);
  const accountInvalid = account.trim() !== '' && !uuidPattern.test(account.trim());

  const run = () => {
    if (accountInvalid) return;
    mutation.mutate({ date, ...(account.trim() ? { account: account.trim() } : {}) });
  };

  return (
    <form
      noValidate
      className={styles.stack}
      aria-label={t('reconciliation.invariants.formLabel')}
      onSubmit={(event) => {
        event.preventDefault();
        run();
      }}
    >
      <p className={styles.muted}>{t('reconciliation.invariants.intro')}</p>
      <div className={styles.grid}>
        <DatePicker
          label={t('reconciliation.invariants.date')}
          value={parseDate(date)}
          onChange={(value) => {
            if (value) setDate(value.toString());
          }}
        />
        <TextField
          label={t('reconciliation.invariants.account')}
          helperText={t('reconciliation.invariants.accountHelp')}
          value={account}
          onChange={setAccount}
          errorMessage={accountInvalid ? t('reconciliation.invariants.accountInvalid') : undefined}
        />
      </div>
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('reconciliation.invariants.failed')} />
      ) : null}
      <div className={styles.actions}>
        <Button variant="primary" isLoading={mutation.isPending} onPress={run}>
          {t('reconciliation.invariants.run')}
        </Button>
      </div>
      {result ? (
        <div className={styles.stack}>
          <Banner
            variant={result.status === 'PASS' ? 'success' : 'warning'}
            title={
              result.status === 'PASS'
                ? t('reconciliation.invariants.allPass', { date: fmt.date(result.asOf) })
                : t('reconciliation.invariants.someFail', {
                    count: result.breaks,
                    date: fmt.date(result.asOf),
                  })
            }
          />
          <ResultTable results={result.results} />
        </div>
      ) : null}
    </form>
  );
}
