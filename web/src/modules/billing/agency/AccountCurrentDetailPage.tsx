import { Flag } from 'lucide-react';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import {
  Banner,
  DataTable,
  EmptyState,
  KeyValueList,
  StatusPill,
  booleanColumn,
  dateColumn,
  identifierColumn,
  moneyColumn,
  statusColumn,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { StatementStatePill } from './AccountCurrentsPage';
import { useAccountCurrent, type AccountCurrentGetResponse, type AccountCurrentItem } from './api';
import { DisputeDialog } from './DisputeDialogs';
import { canWorkAgency } from './roles';

function ItemsTable({ data }: { data: AccountCurrentGetResponse }) {
  const { t } = useTranslation('billing');
  const [selected, setSelected] = useState<string[]>([]);
  const [disputing, setDisputing] = useState<string[] | null>(null);
  const [heldCount, setHeldCount] = useState<number | null>(null);
  const canDispute = canWorkAgency();

  const columns = useMemo<DataColumn<AccountCurrentItem>[]>(
    () => [
      identifierColumn<AccountCurrentItem>(
        'invoice',
        t('accountCurrent.columns.invoice'),
        (i) => i.invoiceNumber ?? null,
        { size: 170 },
      ),
      dateColumn<AccountCurrentItem>(
        'collectedOn',
        t('accountCurrent.columns.collectedOn'),
        (i) => i.collectedOn ?? null,
        { size: 130 },
      ),
      moneyColumn<AccountCurrentItem>(
        'billed',
        t('accountCurrent.columns.billed'),
        (i) => i.billed?.amount ?? null,
        { currency: 'EUR' },
      ),
      moneyColumn<AccountCurrentItem>(
        'collected',
        t('accountCurrent.columns.collected'),
        (i) => i.collected.amount,
        { currency: 'EUR' },
      ),
      statusColumn<AccountCurrentItem>(
        'status',
        t('accountCurrent.columns.status'),
        (i) => i.status,
        (i) => (
          <StatusPill
            semantic={i.status === 'APPLIED' ? 'success' : 'warning'}
            text={t(`accountCurrent.itemStatus.${i.status}`)}
            announceChanges={false}
          />
        ),
        { size: 150 },
      ),
      booleanColumn<AccountCurrentItem>(
        'disputed',
        t('accountCurrent.columns.disputed'),
        (i) => i.disputed,
        { size: 110 },
      ),
    ],
    [t],
  );

  const bulkActions = useMemo(
    () =>
      canDispute
        ? [
            {
              id: 'dispute',
              label: t('accountCurrent.dispute.open'),
              icon: Flag,
              onAction: (ids: string[]) => {
                setDisputing(ids);
              },
            },
          ]
        : [],
    [canDispute, t],
  );

  return (
    <div className={styles.stack}>
      {heldCount !== null ? (
        <Banner
          variant="success"
          title={t('accountCurrent.dispute.held', { count: heldCount })}
          onDismiss={() => {
            setHeldCount(null);
          }}
        />
      ) : null}
      <DataTable<AccountCurrentItem>
        aria-label={t('accountCurrent.itemsTitle')}
        columns={columns}
        data={data.items}
        getRowId={(i) => i.itemId}
        getRowState={(i) =>
          i.disputed ? { lockedReason: t('accountCurrent.disputedLock') } : undefined
        }
        searchable={false}
        showDensityToggle={false}
        showColumnSettings={false}
        selectable={canDispute}
        selectedIds={selected}
        onSelectionChange={setSelected}
        bulkActions={bulkActions}
        emptyState={
          <EmptyState
            kind="first-use"
            headingLevel={3}
            headline={t('accountCurrent.itemsEmptyTitle')}
            description={t('accountCurrent.itemsEmptyBody')}
          />
        }
      />
      {disputing ? (
        <DisputeDialog
          kind="items"
          statementId={data.statement.statementId}
          ids={disputing}
          onClose={() => {
            setDisputing(null);
          }}
          onDone={(held) => {
            setDisputing(null);
            setSelected([]);
            setHeldCount(held);
          }}
        />
      ) : null}
    </div>
  );
}

function Details({ data }: { data: AccountCurrentGetResponse }) {
  const { t } = useTranslation('billing');
  const fmt = useFormat();
  const s = data.statement;
  return (
    <>
      <PageHeader
        overline={t('accountCurrents.title')}
        title={s.producerCode}
        recordId={`${s.period} · ${s.currency}`}
        subtitle={<StatementStatePill state={s.state} />}
        facts={[
          {
            id: 'period',
            label: t('accountCurrent.facts.period'),
            value: `${fmt.date(s.periodFrom)} – ${fmt.date(s.periodTo)}`,
          },
          ...(s.frozenAt
            ? [
                {
                  id: 'frozen',
                  label: t('accountCurrent.facts.frozenAt'),
                  value: fmt.dateTime(s.frozenAt),
                },
              ]
            : []),
        ]}
        actions={
          <>
            <LinkButton variant="primary" to="/billing/commission">
              {t('commission.open')}
            </LinkButton>
            <LinkButton variant="secondary" to="/billing/account-currents">
              {t('accountCurrent.back')}
            </LinkButton>
          </>
        }
      />
      {s.state === 'OPEN' ? (
        <Banner variant="info" live="none" title={t('accountCurrent.openNote')} />
      ) : null}
      <div className={styles.stack}>
        <Section title={t('accountCurrent.summaryTitle')} family="brand">
          <KeyValueList
            moneyOnly
            aria-label={t('accountCurrent.summaryTitle')}
            items={[
              {
                id: 'billed',
                label: t('accountCurrents.columns.premiumBilled'),
                value: fmt.money(s.premiumBilled),
              },
              {
                id: 'commission',
                label: t('accountCurrents.columns.commission'),
                value: fmt.money(s.commission),
              },
              {
                id: 'collected',
                label: t('accountCurrents.columns.collected'),
                value: fmt.money(s.collected),
              },
              {
                id: 'balance',
                label: t('accountCurrents.columns.balance'),
                value: fmt.money(s.balance),
              },
            ]}
          />
          <p className={styles.muted}>{t('accountCurrent.balanceNote')}</p>
        </Section>
        <Section title={t('accountCurrent.itemsTitle')} family="teal" count={data.items.length}>
          <ItemsTable data={data} />
        </Section>
      </div>
    </>
  );
}

/** One statement: the collected items (dispute a selection with a reason) and the figures of the month. */
export function AccountCurrentDetailPage() {
  const { statementId = '' } = useParams();
  const { t } = useTranslation('billing');
  const query = useAccountCurrent(statementId);
  return (
    <div className={styles.page}>
      <QueryView query={query} notFoundMessage={t('accountCurrent.notFound')}>
        {(data) => <Details data={data} />}
      </QueryView>
    </div>
  );
}
