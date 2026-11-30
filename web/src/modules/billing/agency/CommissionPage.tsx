import { Flag } from 'lucide-react';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  Banner,
  Button,
  DataTable,
  EmptyState,
  StatusPill,
  actionsColumn,
  booleanColumn,
  identifierColumn,
  moneyColumn,
  percentColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import {
  useCommissionStatements,
  type AgencyFilter,
  type CommissionLine,
  type CommissionRunPaymentsResponse,
  type CommissionStatement,
  type CommissionStatementsItem,
} from './api';
import { CalculateSection, SimulateSection } from './CalculateSimulateSections';
import { ApproveDialog, RunPaymentsDialog } from './CommissionDialogs';
import { DisputeDialog } from './DisputeDialogs';
import { FilterBar } from './FilterBar';
import { canApproveCommission, canWorkAgency } from './roles';

type Dialog =
  | { kind: 'approve'; statement: CommissionStatement }
  | { kind: 'pay'; statement: CommissionStatement }
  | { kind: 'dispute'; ids: string[] };

function PaymentOutcome({
  result,
  onDismiss,
}: {
  result: CommissionRunPaymentsResponse;
  onDismiss: () => void;
}) {
  const { t } = useTranslation('billing');
  const fmt = useFormat();
  const variant =
    result.outcome === 'PAID' ? 'success' : result.outcome === 'ZERO_NET' ? 'warning' : 'info';
  return (
    <Banner
      variant={variant}
      title={t(`commission.payments.outcome.${result.outcome}.title`)}
      onDismiss={onDismiss}
    >
      <p>
        {t(`commission.payments.outcome.${result.outcome}.body`, {
          number: result.payment?.disbursementNumber ?? '',
          held: result.heldLines.length,
        })}
      </p>
      <p>
        {t('commission.payments.amounts', {
          gross: fmt.money(result.gross),
          offset: fmt.money(result.offset),
          net: fmt.money(result.net),
        })}
      </p>
      {result.heldLines.length > 0 && result.outcome !== 'NOTHING_PAYABLE' ? (
        <p>{t('commission.payments.heldNote', { count: result.heldLines.length })}</p>
      ) : null}
    </Banner>
  );
}

function StatementsTable({
  items,
  selectedId,
  onSelect,
  onAct,
}: {
  items: readonly CommissionStatementsItem[];
  selectedId: string | null;
  onSelect: (statementId: string) => void;
  onAct: (dialog: Dialog) => void;
}) {
  const { t } = useTranslation('billing');
  const rows = useMemo(() => items.map((i) => i.statement), [items]);
  const canApprove = canApproveCommission();
  const canWork = canWorkAgency();

  const columns = useMemo<DataColumn<CommissionStatement>[]>(
    () => [
      identifierColumn<CommissionStatement>(
        'producer',
        t('agency.columns.producerCode'),
        (s) => s.producerCode,
        { size: 160 },
      ),
      textColumn<CommissionStatement>('period', t('agency.columns.period'), (s) => s.period, {
        size: 100,
      }),
      statusColumn<CommissionStatement>(
        'state',
        t('agency.columns.state'),
        (s) => s.state,
        (s) => (
          <StatusPill
            semantic={s.state === 'APPROVED' ? 'success' : 'pending-approval'}
            text={t(`commission.state.${s.state}`)}
            announceChanges={false}
          />
        ),
        { size: 200 },
      ),
      moneyColumn<CommissionStatement>(
        'earned',
        t('commission.columns.earned'),
        (s) => s.earned.amount,
        { currency: 'EUR' },
      ),
      moneyColumn<CommissionStatement>(
        'clawedBack',
        t('commission.columns.clawedBack'),
        (s) => s.clawedBack.amount,
        { currency: 'EUR' },
      ),
      moneyColumn<CommissionStatement>(
        'commission',
        t('commission.columns.commission'),
        (s) => s.commission.amount,
        { currency: 'EUR' },
      ),
      moneyColumn<CommissionStatement>(
        'paid',
        t('commission.columns.paid'),
        (s) => s.paid?.amount ?? null,
        { currency: 'EUR', size: 130 },
      ),
      actionsColumn<CommissionStatement>(
        t('commission.columns.actions'),
        (s) => (
          <div className={styles.actions}>
            <Button
              variant="secondary"
              size="sm"
              onPress={() => {
                onSelect(s.statementId);
              }}
            >
              {t('commission.lines.show')}
            </Button>
            {s.state === 'CALCULATED' && canApprove ? (
              <Button
                variant="primary"
                size="sm"
                onPress={() => {
                  onAct({ kind: 'approve', statement: s });
                }}
              >
                {t('commission.approve.open')}
              </Button>
            ) : null}
            {s.state === 'APPROVED' && canWork ? (
              <Button
                variant="primary"
                size="sm"
                onPress={() => {
                  onAct({ kind: 'pay', statement: s });
                }}
              >
                {t('commission.payments.open')}
              </Button>
            ) : null}
          </div>
        ),
        { size: 300 },
      ),
    ],
    [t, canApprove, canWork, onSelect, onAct],
  );

  return (
    <SimpleTable<CommissionStatement>
      aria-label={t('commission.statementsTitle')}
      columns={columns}
      data={rows}
      getRowId={(s) => s.statementId}
      getRowLabel={(s) => `${s.producerCode} ${s.period}${s.statementId === selectedId ? '*' : ''}`}
      emptyState={
        <EmptyState
          kind="first-use"
          headingLevel={3}
          headline={t('commission.emptyTitle')}
          description={t('commission.emptyBody')}
        />
      }
    />
  );
}

function LinesTable({
  statement,
  lines,
  onDispute,
}: {
  statement: CommissionStatement;
  lines: readonly CommissionLine[];
  onDispute: (ids: string[]) => void;
}) {
  const { t } = useTranslation('billing');
  const [selected, setSelected] = useState<string[]>([]);
  const canWork = canWorkAgency();

  const columns = useMemo<DataColumn<CommissionLine>[]>(
    () => [
      identifierColumn<CommissionLine>(
        'invoice',
        t('commission.lines.invoice'),
        (l) => l.invoiceNumber ?? null,
        { size: 160 },
      ),
      statusColumn<CommissionLine>(
        'kind',
        t('commission.lines.kind'),
        (l) => l.kind,
        (l) => (
          <StatusPill
            semantic={l.kind === 'CLAWBACK' ? 'warning' : 'info'}
            text={t(`commission.lines.kinds.${l.kind}`)}
            announceChanges={false}
          />
        ),
        { size: 140 },
      ),
      moneyColumn<CommissionLine>('base', t('commission.lines.base'), (l) => l.base.amount, {
        currency: 'EUR',
      }),
      percentColumn<CommissionLine>(
        'share',
        t('commission.lines.share'),
        (l) => Number(l.sharePct),
        {
          size: 110,
        },
      ),
      percentColumn<CommissionLine>('rate', t('commission.lines.rate'), (l) => Number(l.ratePct), {
        size: 110,
      }),
      moneyColumn<CommissionLine>(
        'commission',
        t('commission.lines.commission'),
        (l) => l.commission.amount,
        { currency: 'EUR' },
      ),
      booleanColumn<CommissionLine>('disputed', t('commission.lines.disputed'), (l) => l.disputed, {
        size: 110,
      }),
    ],
    [t],
  );

  const bulkActions = useMemo(
    () =>
      canWork
        ? [
            {
              id: 'dispute',
              label: t('commission.lines.dispute'),
              icon: Flag,
              onAction: onDispute,
            },
          ]
        : [],
    [canWork, onDispute, t],
  );

  return (
    <DataTable<CommissionLine>
      aria-label={t('commission.lines.title', {
        producer: statement.producerCode,
        period: statement.period,
      })}
      columns={columns}
      data={[...lines]}
      getRowId={(l) => l.lineId}
      getRowState={(l) =>
        l.disputed ? { lockedReason: t('commission.lines.disputedLock') } : undefined
      }
      searchable={false}
      showDensityToggle={false}
      showColumnSettings={false}
      selectable={canWork}
      selectedIds={selected}
      onSelectionChange={setSelected}
      bulkActions={bulkActions}
      emptyState={
        <EmptyState
          kind="first-use"
          headingLevel={3}
          headline={t('commission.lines.emptyTitle')}
          description={t('commission.lines.emptyBody')}
        />
      }
    />
  );
}

/** Commission: calculate a month, read the statements and their lines, approve (manager), pay, dispute, simulate. */
export function CommissionPage() {
  const { t } = useTranslation('billing');
  const [filter, setFilter] = useState<AgencyFilter>({ producerCode: '', period: '' });
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [paid, setPaid] = useState<CommissionRunPaymentsResponse | null>(null);
  const [approved, setApproved] = useState(false);
  const [heldCount, setHeldCount] = useState<number | null>(null);
  const query = useCommissionStatements(filter);
  const close = () => {
    setDialog(null);
  };
  const statementItems: readonly CommissionStatementsItem[] = query.data?.items ?? [];
  const selected = statementItems.find((i) => i.statement.statementId === selectedId) ?? null;

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('commission.title')}
        description={t('commission.subtitle')}
        actions={
          <LinkButton variant="secondary" to="/billing/account-currents">
            {t('accountCurrents.open')}
          </LinkButton>
        }
      />
      {canWorkAgency() ? (
        <Section title={t('commission.calculate.title')} family="brand">
          <CalculateSection
            onDone={(producerCode, period) => {
              setFilter({ producerCode, period });
              setSelectedId(null);
            }}
          />
        </Section>
      ) : null}
      <Section
        title={t('commission.statementsTitle')}
        family="teal"
        count={query.data ? statementItems.length : undefined}
      >
        <FilterBar filter={filter} onApply={setFilter} />
        {approved ? (
          <Banner
            variant="success"
            title={t('commission.approve.done')}
            onDismiss={() => {
              setApproved(false);
            }}
          />
        ) : null}
        {paid ? (
          <PaymentOutcome
            result={paid}
            onDismiss={() => {
              setPaid(null);
            }}
          />
        ) : null}
        <QueryView query={query}>
          {(page) => (
            <StatementsTable
              items={page.items}
              selectedId={selectedId}
              onSelect={setSelectedId}
              onAct={setDialog}
            />
          )}
        </QueryView>
      </Section>
      {selected ? (
        <Section
          title={t('commission.lines.title', {
            producer: selected.statement.producerCode,
            period: selected.statement.period,
          })}
          family="plum"
          count={selected.lines.length}
        >
          {heldCount !== null ? (
            <Banner
              variant="success"
              title={t('commission.lines.held', { count: heldCount })}
              onDismiss={() => {
                setHeldCount(null);
              }}
            />
          ) : null}
          <LinesTable
            statement={selected.statement}
            lines={selected.lines}
            onDispute={(ids) => {
              setDialog({ kind: 'dispute', ids });
            }}
          />
        </Section>
      ) : null}
      <Section title={t('commission.simulate.title')} family="ochre">
        <SimulateSection />
      </Section>
      {dialog?.kind === 'approve' ? (
        <ApproveDialog
          statement={dialog.statement}
          onClose={close}
          onDone={() => {
            close();
            setApproved(true);
          }}
        />
      ) : null}
      {dialog?.kind === 'pay' ? (
        <RunPaymentsDialog
          statement={dialog.statement}
          onClose={close}
          onDone={(response) => {
            close();
            setPaid(response);
          }}
        />
      ) : null}
      {dialog?.kind === 'dispute' && selected ? (
        <DisputeDialog
          kind="lines"
          statementId={selected.statement.statementId}
          ids={dialog.ids}
          onClose={close}
          onDone={(held) => {
            close();
            setHeldCount(held);
          }}
        />
      ) : null}
    </div>
  );
}
