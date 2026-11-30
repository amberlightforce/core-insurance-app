import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  KeyValueList,
  PercentField,
  TextField,
  announce,
} from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import {
  calculateCommission,
  isPeriod,
  previousMonth,
  simulateCommission,
  useAgencyMutation,
  type CommissionCalculateResponse,
  type CommissionSimulateResponse,
} from './api';

interface Inputs {
  producerCode: string;
  period: string;
  currency: string;
}

function InputFields({
  value,
  tried,
  onChange,
}: {
  value: Inputs;
  tried: boolean;
  onChange: (value: Inputs) => void;
}) {
  const { t } = useTranslation('billing');
  return (
    <>
      <TextField
        label={t('agency.filter.producerCode')}
        isRequired
        maxLength={128}
        value={value.producerCode}
        onChange={(v) => {
          onChange({ ...value, producerCode: v });
        }}
        errorMessage={tried && value.producerCode.trim() === '' ? t('agency.required') : undefined}
      />
      <TextField
        label={t('agency.filter.period')}
        helperText={t('agency.filter.periodHelp')}
        isRequired
        maxLength={7}
        value={value.period}
        onChange={(v) => {
          onChange({ ...value, period: v });
        }}
        errorMessage={tried && !isPeriod(value.period) ? t('agency.periodInvalid') : undefined}
      />
      <TextField
        label={t('commission.currency')}
        isRequired
        maxLength={3}
        value={value.currency}
        onChange={(v) => {
          onChange({ ...value, currency: v.toUpperCase() });
        }}
        errorMessage={
          tried && value.currency.trim().length !== 3 ? t('agency.required') : undefined
        }
      />
    </>
  );
}

const valid = (v: Inputs) =>
  v.producerCode.trim() !== '' && isPeriod(v.period) && v.currency.trim().length === 3;

/** Calculate the commission of one intermediary for one month; lines already calculated are kept (idempotent). */
export function CalculateSection({
  onDone,
}: {
  onDone: (producerCode: string, period: string) => void;
}) {
  const { t } = useTranslation('billing');
  const { keyFor, release } = useIdempotencyKey();
  const [inputs, setInputs] = useState<Inputs>({
    producerCode: '',
    period: previousMonth(),
    currency: 'EUR',
  });
  const [tried, setTried] = useState(false);
  const [result, setResult] = useState<CommissionCalculateResponse | null>(null);
  const mutation = useAgencyMutation(calculateCommission, (response) => {
    release();
    setResult(response);
    announce(t('commission.calculate.done'));
    onDone(inputs.producerCode.trim(), inputs.period.trim());
  });

  return (
    <form
      noValidate
      className={styles.stack}
      aria-label={t('commission.calculate.title')}
      onSubmit={(e) => {
        e.preventDefault();
      }}
    >
      <p className={styles.muted}>{t('commission.calculate.lead')}</p>
      <div className={styles.row}>
        <InputFields value={inputs} tried={tried} onChange={setInputs} />
        <Button
          variant="primary"
          isDisabled={mutation.isPending}
          onPress={() => {
            setTried(true);
            if (!valid(inputs)) return;
            const request = {
              producerCode: inputs.producerCode.trim(),
              period: inputs.period.trim(),
              currency: inputs.currency.trim(),
            };
            mutation.mutate({ request, key: keyFor(request) });
          }}
        >
          {t('commission.calculate.submit')}
        </Button>
      </div>
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('commission.calculate.failed')} />
      ) : null}
      {result ? (
        <Banner
          variant={result.skipped.length > 0 ? 'warning' : 'success'}
          title={t('commission.calculate.result', { count: result.addedLines.length })}
        >
          {result.skipped.length > 0
            ? t('commission.calculate.skipped', { count: result.skipped.length })
            : t('commission.calculate.kept')}
          {result.skipped.length > 0 ? (
            <ul>
              {result.skipped.slice(0, 5).map((s) => (
                <li key={s}>{s}</li>
              ))}
            </ul>
          ) : null}
        </Banner>
      ) : null}
    </form>
  );
}

/** What a draft commission rate would have paid on the collected items of a month, without storing anything. */
export function SimulateSection() {
  const { t } = useTranslation('billing');
  const fmt = useFormat();
  const { keyFor, release } = useIdempotencyKey();
  const [inputs, setInputs] = useState<Inputs>({
    producerCode: '',
    period: previousMonth(),
    currency: 'EUR',
  });
  const [rate, setRate] = useState<number | null>(null);
  const [tried, setTried] = useState(false);
  const [result, setResult] = useState<CommissionSimulateResponse | null>(null);
  const mutation = useAgencyMutation(simulateCommission, (response) => {
    release();
    setResult(response);
  });

  return (
    <form
      noValidate
      className={styles.stack}
      aria-label={t('commission.simulate.title')}
      onSubmit={(e) => {
        e.preventDefault();
      }}
    >
      <p className={styles.muted}>{t('commission.simulate.lead')}</p>
      <div className={styles.row}>
        <InputFields value={inputs} tried={tried} onChange={setInputs} />
        <PercentField
          label={t('commission.simulate.rate')}
          isRequired
          value={rate}
          onChange={setRate}
          minValue={0}
          maxValue={100}
          {...(tried && rate === null ? { errorMessage: t('agency.required') } : {})}
        />
        <Button
          variant="secondary"
          isDisabled={mutation.isPending}
          onPress={() => {
            setTried(true);
            if (!valid(inputs) || rate === null) return;
            const request = {
              producerCode: inputs.producerCode.trim(),
              period: inputs.period.trim(),
              currency: inputs.currency.trim(),
              draftRatePct: rate.toFixed(4),
            };
            mutation.mutate({ request, key: keyFor(request) });
          }}
        >
          {t('commission.simulate.submit')}
        </Button>
      </div>
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('commission.simulate.failed')} />
      ) : null}
      {result ? (
        <KeyValueList
          moneyOnly
          aria-label={t('commission.simulate.title')}
          items={[
            { id: 'base', label: t('commission.simulate.base'), value: fmt.money(result.base) },
            {
              id: 'current',
              label: t('commission.simulate.current'),
              value: fmt.money(result.currentCommission),
            },
            {
              id: 'draft',
              label: t('commission.simulate.draft'),
              value: fmt.money(result.draftCommission),
            },
            {
              id: 'diff',
              label: t('commission.simulate.difference'),
              value: fmt.money(result.difference),
            },
            {
              id: 'count',
              label: t('commission.simulate.itemCount'),
              value: String(result.itemCount),
            },
          ]}
        />
      ) : null}
    </form>
  );
}
