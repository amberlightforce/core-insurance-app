import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import {
  EmptyState,
  StatusPill,
  identifierColumn,
  moneyColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import {
  useAccountCurrents,
  type AccountCurrentListItem,
  type AccountCurrentStatement,
  type AgencyFilter,
} from './api';
import { FilterBar } from './FilterBar';

export function StatementStatePill({ state }: { state: AccountCurrentStatement['state'] }) {
  const { t } = useTranslation('billing');
  return (
    <StatusPill
      semantic={state === 'FROZEN' ? 'success' : 'info'}
      text={t(`agency.statementState.${state}`)}
      announceChanges={false}
    />
  );
}

function StatementTable({ items }: { items: readonly AccountCurrentListItem[] }) {
  const { t } = useTranslation('billing');
  const navigate = useNavigate();
  const rows = useMemo(() => items.map((i) => i.statement), [items]);
  const columns = useMemo<DataColumn<AccountCurrentStatement>[]>(
    () => [
      identifierColumn<AccountCurrentStatement>(
        'producer',
        t('agency.columns.producerCode'),
        (s) => s.producerCode,
        { size: 170 },
      ),
      textColumn<AccountCurrentStatement>('period', t('agency.columns.period'), (s) => s.period, {
        size: 110,
      }),
      statusColumn<AccountCurrentStatement>(
        'state',
        t('agency.columns.state'),
        (s) => s.state,
        (s) => <StatementStatePill state={s.state} />,
        { size: 150 },
      ),
      moneyColumn<AccountCurrentStatement>(
        'billed',
        t('accountCurrents.columns.premiumBilled'),
        (s) => s.premiumBilled.amount,
        { currency: 'EUR' },
      ),
      moneyColumn<AccountCurrentStatement>(
        'commission',
        t('accountCurrents.columns.commission'),
        (s) => s.commission.amount,
        { currency: 'EUR' },
      ),
      moneyColumn<AccountCurrentStatement>(
        'collected',
        t('accountCurrents.columns.collected'),
        (s) => s.collected.amount,
        { currency: 'EUR' },
      ),
      moneyColumn<AccountCurrentStatement>(
        'balance',
        t('accountCurrents.columns.balance'),
        (s) => s.balance.amount,
        { currency: 'EUR' },
      ),
      textColumn<AccountCurrentStatement>(
        'items',
        t('accountCurrents.columns.items'),
        (s) =>
          s.disputedCount
            ? t('accountCurrents.itemsDisputed', { count: s.itemCount, disputed: s.disputedCount })
            : String(s.itemCount),
        { size: 150 },
      ),
    ],
    [t],
  );

  return (
    <SimpleTable<AccountCurrentStatement>
      aria-label={t('accountCurrents.listTitle')}
      columns={columns}
      data={rows}
      getRowId={(s) => s.statementId}
      onOpen={(s) => {
        void navigate(`/billing/account-currents/${encodeURIComponent(s.statementId)}`);
      }}
      emptyState={
        <EmptyState
          kind="first-use"
          headingLevel={3}
          headline={t('accountCurrents.emptyTitle')}
          description={t('accountCurrents.emptyBody')}
        />
      }
    />
  );
}

/** Account-currents: the intermediary statements per month, derived live while the month is open and frozen after. */
export function AccountCurrentsPage() {
  const { t } = useTranslation('billing');
  const [filter, setFilter] = useState<AgencyFilter>({ producerCode: '', period: '' });
  const query = useAccountCurrents(filter);

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('accountCurrents.title')}
        description={t('accountCurrents.subtitle')}
        actions={
          <>
            <LinkButton variant="primary" to="/billing/commission">
              {t('commission.open')}
            </LinkButton>
            <LinkButton variant="secondary" to="/billing">
              {t('refunds.backToBilling')}
            </LinkButton>
          </>
        }
      />
      <Section
        title={t('accountCurrents.listTitle')}
        family="teal"
        count={query.data?.items.length}
      >
        <FilterBar filter={filter} onApply={setFilter} />
        <QueryView query={query}>{(page) => <StatementTable items={page.items} />}</QueryView>
      </Section>
    </div>
  );
}
