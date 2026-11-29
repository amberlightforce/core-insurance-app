import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';

import {
  Banner,
  KpiTile,
  StatusPill,
  dateColumn,
  identifierColumn,
  moneyColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import type {
  BankReconciliationBreak,
  BankStatementLineView,
  ReconciliationBankResponse,
} from './api';

type LineStatus = BankStatementLineView['status'];

const lineTone: Record<LineStatus, 'success' | 'warning' | 'info' | 'error'> = {
  MATCHED: 'success',
  PARTIAL: 'warning',
  SUSPENSE: 'info',
  UNMATCHED: 'error',
};

function LineStatusPill({ status }: { status: LineStatus }) {
  const { t } = useTranslation('billing');
  return (
    <StatusPill
      semantic={lineTone[status]}
      text={t(`reconciliation.lineStatus.${status}`)}
      announceChanges={false}
    />
  );
}

function LinesTable({ lines }: { lines: readonly BankStatementLineView[] }) {
  const { t } = useTranslation('billing');
  const columns = useMemo<DataColumn<BankStatementLineView>[]>(
    () => [
      identifierColumn<BankStatementLineView>('lineNo', t('reconciliation.lines.lineNo'), (l) =>
        String(l.lineNo),
      ),
      dateColumn<BankStatementLineView>(
        'booking',
        t('reconciliation.lines.bookingDate'),
        (l) => l.bookingDate,
      ),
      textColumn<BankStatementLineView>('direction', t('reconciliation.lines.direction'), (l) =>
        t(`reconciliation.direction.${l.direction}`),
      ),
      moneyColumn<BankStatementLineView>(
        'amount',
        t('reconciliation.lines.amount'),
        (l) => l.amount.amount,
        { currency: 'EUR' },
      ),
      textColumn<BankStatementLineView>(
        'reference',
        t('reconciliation.lines.reference'),
        (l) => l.reference,
      ),
      statusColumn<BankStatementLineView>(
        'status',
        t('reconciliation.lines.status'),
        (l) => l.status,
        (l) => <LineStatusPill status={l.status} />,
        { size: 170 },
      ),
      textColumn<BankStatementLineView>('note', t('reconciliation.lines.note'), (l) => l.note),
    ],
    [t],
  );
  return (
    <SimpleTable<BankStatementLineView>
      aria-label={t('reconciliation.lines.title')}
      columns={columns}
      data={[...lines]}
      getRowId={(l) => String(l.lineNo)}
    />
  );
}

function BreaksTable({ breaks }: { breaks: readonly BankReconciliationBreak[] }) {
  const { t } = useTranslation('billing');
  const columns = useMemo<DataColumn<BankReconciliationBreak>[]>(
    () => [
      statusColumn<BankReconciliationBreak>(
        'kind',
        t('reconciliation.breaks.kind'),
        (b) => b.kind,
        (b) => (
          <StatusPill
            semantic="warning"
            text={t(`reconciliation.breaks.kinds.${b.kind}`)}
            announceChanges={false}
          />
        ),
        { size: 230 },
      ),
      identifierColumn<BankReconciliationBreak>('lineNo', t('reconciliation.lines.lineNo'), (b) =>
        b.lineNo === undefined ? null : String(b.lineNo),
      ),
      moneyColumn<BankReconciliationBreak>(
        'amount',
        t('reconciliation.lines.amount'),
        (b) => b.amount?.amount,
        { currency: 'EUR' },
      ),
      moneyColumn<BankReconciliationBreak>(
        'difference',
        t('reconciliation.breaks.difference'),
        (b) => b.difference?.amount,
        { currency: 'EUR' },
      ),
      textColumn<BankReconciliationBreak>(
        'reference',
        t('reconciliation.lines.reference'),
        (b) => b.reference,
      ),
      textColumn<BankReconciliationBreak>('note', t('reconciliation.lines.note'), (b) => b.note),
    ],
    [t],
  );
  return (
    <SimpleTable<BankReconciliationBreak>
      aria-label={t('reconciliation.breaks.title')}
      columns={columns}
      data={[...breaks]}
      getRowId={(b) => `${b.kind}-${String(b.lineNo ?? '')}-${b.reference ?? ''}`}
    />
  );
}

/** Result of an import: counts per outcome, the breaks that need a person, and the statement lines with their match. */
export function ResultSection({ result }: { result: ReconciliationBankResponse }) {
  const { t } = useTranslation('billing');
  const fmt = useFormat();
  const s = result.statement;
  return (
    <div className={styles.stack}>
      {result.duplicate ? (
        <Banner variant="info" title={t('reconciliation.import.duplicate')}>
          {t('reconciliation.import.duplicateBody')}
        </Banner>
      ) : null}
      <p className={styles.muted}>
        {t('reconciliation.result.summary', {
          account: s.maskedBankAccount,
          ref: s.statementRef,
          from: fmt.date(s.fromDate),
          to: fmt.date(s.toDate),
          opening: fmt.money(s.openingBalance),
          closing: fmt.money(s.closingBalance),
        })}
      </p>
      <div className={styles.cards}>
        <KpiTile label={t('reconciliation.lineStatus.MATCHED')} value={s.matchedCount} />
        <KpiTile label={t('reconciliation.lineStatus.PARTIAL')} value={s.partialCount} />
        <KpiTile label={t('reconciliation.lineStatus.SUSPENSE')} value={s.suspenseCount} />
        <KpiTile label={t('reconciliation.lineStatus.UNMATCHED')} value={s.unmatchedCount} />
      </div>
      {result.breaks.length === 0 ? (
        <Banner variant="success" title={t('reconciliation.breaks.none')} />
      ) : (
        <>
          <h3 className={styles.sectionTitle}>
            {t('reconciliation.breaks.title')} ({result.breaks.length})
          </h3>
          <BreaksTable breaks={result.breaks} />
        </>
      )}
      <h3 className={styles.sectionTitle}>{t('reconciliation.lines.title')}</h3>
      <LinesTable lines={result.lines} />
    </div>
  );
}
