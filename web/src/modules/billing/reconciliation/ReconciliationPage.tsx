import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import styles from '../../staff/staff.module.css';
import { currentRoles } from '../refunds/roles';
import type { ReconciliationBankResponse } from './api';
import { ImportSection } from './ImportSection';
import { InvariantsSection } from './InvariantsSection';
import { ResultSection } from './ResultSection';

const importRoles = ['Staff.Billing', 'Staff.BillingManager'];

/** Bank reconciliation: import a statement, see the match per line and the breaks, and run the sub-ledger invariants. */
export function ReconciliationPage() {
  const { t } = useTranslation('billing');
  const [result, setResult] = useState<ReconciliationBankResponse | null>(null);
  const canImport = currentRoles().some((r) => importRoles.includes(r));

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('reconciliation.title')}
        description={t('reconciliation.subtitle')}
        actions={
          <LinkButton variant="secondary" to="/billing/write-offs">
            {t('writeOffs.open')}
          </LinkButton>
        }
      />
      {canImport ? (
        <Section title={t('reconciliation.import.title')} family="brand">
          <ImportSection onImported={setResult} />
        </Section>
      ) : null}
      {result ? (
        <Section
          title={t('reconciliation.result.title')}
          family={result.status === 'MATCHED' ? 'success' : 'warning'}
          count={result.breaks.length}
        >
          <ResultSection result={result} />
        </Section>
      ) : null}
      <Section title={t('reconciliation.invariants.title')} family="teal">
        <InvariantsSection />
      </Section>
    </div>
  );
}
