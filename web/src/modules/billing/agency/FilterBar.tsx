import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Button, TextField } from '../../../design-system';
import styles from '../../staff/staff.module.css';
import { isPeriod, type AgencyFilter } from './api';

/** Producer code and month filter of the agency screens; applied with the button so a query is not sent per keystroke. */
export function FilterBar({
  filter,
  onApply,
}: {
  filter: AgencyFilter;
  onApply: (filter: AgencyFilter) => void;
}) {
  const { t } = useTranslation('billing');
  const [producerCode, setProducerCode] = useState(filter.producerCode);
  const [period, setPeriod] = useState(filter.period);
  const periodBad = period.trim() !== '' && !isPeriod(period);

  const apply = () => {
    if (periodBad) return;
    onApply({ producerCode: producerCode.trim(), period: period.trim() });
  };

  return (
    <form
      noValidate
      className={styles.row}
      aria-label={t('agency.filter.label')}
      onSubmit={(e) => {
        e.preventDefault();
        apply();
      }}
    >
      <TextField
        label={t('agency.filter.producerCode')}
        value={producerCode}
        maxLength={128}
        onChange={setProducerCode}
        onSubmit={apply}
      />
      <TextField
        label={t('agency.filter.period')}
        helperText={t('agency.filter.periodHelp')}
        value={period}
        maxLength={7}
        onChange={setPeriod}
        onSubmit={apply}
        errorMessage={periodBad ? t('agency.periodInvalid') : undefined}
      />
      <Button variant="secondary" onPress={apply}>
        {t('agency.filter.apply')}
      </Button>
    </form>
  );
}
