import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import staff from '../../staff/staff.module.css';
import styles from '../Reinsurance.module.css';
import { useRiFormat } from '../useRiFormat';
import { useCession } from './api';
import { PlanTable } from './tables';
import { shortId } from './shortId';

/** One cession («Εκχώρηση»): its term and treaty, the shares and the delta written against what was booked before. */
export function CessionPage() {
  const { t } = useTranslation('reinsurance');
  const fmt = useRiFormat();
  const { cessionId = '' } = useParams();
  const query = useCession(cessionId);
  const money = (amount: string) => fmt.money({ amount, currency: 'EUR' });

  return (
    <div className={staff.page}>
      <PageHeader
        overline={t('overline')}
        title={t('cessions.detail.title')}
        recordId={shortId(cessionId)}
        actions={
          <LinkButton variant="secondary" to="/reinsurance/cessions">
            {t('cessions.detail.back')}
          </LinkButton>
        }
      />
      <QueryView query={query} notFoundMessage={t('cessions.detail.notFound')}>
        {(c) => (
          <Section title={t('cessions.detail.section')} meta={t('cessions.detail.meta')}>
            <dl className={styles.tiles}>
              <Fact label={t('cessions.columns.written')} value={money(c.shares.writtenPremium)} />
              <Fact label={t('cessions.columns.target')} value={money(c.shares.target)} />
              <Fact
                label={t('cessions.columns.bookedBefore')}
                value={money(c.deltas.bookedBefore)}
              />
              <Fact label={t('cessions.columns.delta')} value={money(c.deltas.delta)} />
            </dl>
            <PlanTable
              label={t('cessions.detail.section')}
              lines={[
                {
                  termId: c.intervals.termId,
                  treatyId: c.shares.treatyId,
                  contractYear: c.intervals.contractYear,
                  writtenPremium: c.shares.writtenPremium,
                  target: c.shares.target,
                  booked: c.deltas.bookedBefore,
                  delta: c.deltas.delta,
                },
              ]}
            />
            <p className={styles.note}>
              {t('cessions.detail.recorded', {
                mode: c.shares.mode,
                at: fmt.dateTime(c.deltas.recordedAt),
              })}
            </p>
          </Section>
        )}
      </QueryView>
    </div>
  );
}

function Fact({ label, value }: { label: string; value: string }) {
  return (
    <div className={styles.tile}>
      <dt className={styles.tileLabel}>{label}</dt>
      <dd className={styles.tileValue}>{value}</dd>
    </div>
  );
}
