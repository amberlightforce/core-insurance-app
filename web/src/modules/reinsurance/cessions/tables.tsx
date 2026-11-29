import { Link } from 'react-aria-components';
import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';

import {
  EmptyState,
  StatusPill,
  identifierColumn,
  moneyColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { cx } from '../../../design-system/utils/cx';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../Reinsurance.module.css';
import { useRiFormat } from '../useRiFormat';
import { shortId } from './shortId';
import type { DeltaView, ExceptionStatus, PlanLine } from './api';

const currency = 'EUR';

export function ExceptionStatusPill({ status }: { status: ExceptionStatus }) {
  const { t } = useTranslation('reinsurance');
  const text = t(`cessions.exceptionStatus.${status}`);
  switch (status) {
    case 'OPEN':
      return <StatusPill semantic="warning" text={text} announceChanges={false} />;
    case 'ASSIGNED':
      return <StatusPill semantic="info" text={text} announceChanges={false} />;
    case 'RESOLVED':
      return <StatusPill semantic="success" text={text} announceChanges={false} />;
  }
}

/** Per treaty and term: written premium, target, booked and the delta still to book (preview and rerun). */
export function PlanTable({ lines, label }: { lines: PlanLine[]; label: string }) {
  const { t } = useTranslation('reinsurance');
  const fmt = useRiFormat();
  const columns = useMemo<DataColumn<PlanLine>[]>(
    () => [
      identifierColumn<PlanLine>('term', t('cessions.columns.term'), (l) => shortId(l.termId), {
        size: 120,
      }),
      identifierColumn<PlanLine>(
        'treaty',
        t('cessions.columns.treaty'),
        (l) => shortId(l.treatyId),
        {
          size: 120,
        },
      ),
      textColumn<PlanLine>('year', t('cessions.columns.year'), (l) => String(l.contractYear), {
        size: 90,
      }),
      textColumn<PlanLine>(
        'share',
        t('cessions.columns.share'),
        (l) => (l.sharePct ? fmt.percent(l.sharePct) : '—'),
        { size: 110 },
      ),
      moneyColumn<PlanLine>('written', t('cessions.columns.written'), (l) => l.writtenPremium, {
        size: 150,
        currency,
      }),
      moneyColumn<PlanLine>('target', t('cessions.columns.target'), (l) => l.target, {
        size: 150,
        currency,
      }),
      moneyColumn<PlanLine>('booked', t('cessions.columns.booked'), (l) => l.booked, {
        size: 150,
        currency,
      }),
      moneyColumn<PlanLine>('delta', t('cessions.columns.delta'), (l) => l.delta, {
        size: 150,
        currency,
      }),
    ],
    [t, fmt],
  );
  return (
    <SimpleTable<PlanLine>
      aria-label={label}
      columns={columns}
      data={lines}
      getRowId={(l) => `${l.termId ?? 'hypothetical'}|${l.treatyId}|${String(l.contractYear)}`}
      emptyState={
        <EmptyState
          kind="first-use"
          headingLevel={4}
          illustration={<></>}
          headline={t('cessions.preview.noShares')}
        />
      }
    />
  );
}

/** The delta table of an exception or a cession: before, delta and target per cession row written by a run. */
export function DeltaTable({ deltas, label }: { deltas: DeltaView[]; label: string }) {
  const { t } = useTranslation('reinsurance');
  const fmt = useRiFormat();
  const columns = useMemo<DataColumn<DeltaView>[]>(
    () => [
      statusColumn<DeltaView>(
        'cession',
        t('cessions.columns.cession'),
        (d) => d.cessionId,
        (d) => (
          <Link href={`/reinsurance/cessions/${d.cessionId}`} className={cx(styles.wrapId)}>
            {shortId(d.cessionId)}
          </Link>
        ),
        { size: 130 },
      ),
      identifierColumn<DeltaView>(
        'treaty',
        t('cessions.columns.treaty'),
        (d) => shortId(d.treatyId),
        {
          size: 120,
        },
      ),
      textColumn<DeltaView>('year', t('cessions.columns.year'), (d) => String(d.contractYear), {
        size: 90,
      }),
      moneyColumn<DeltaView>('before', t('cessions.columns.bookedBefore'), (d) => d.bookedBefore, {
        size: 150,
        currency,
      }),
      moneyColumn<DeltaView>('delta', t('cessions.columns.delta'), (d) => d.delta, {
        size: 150,
        currency,
      }),
      moneyColumn<DeltaView>('target', t('cessions.columns.target'), (d) => d.target, {
        size: 150,
        currency,
      }),
      textColumn<DeltaView>(
        'recorded',
        t('cessions.columns.recorded'),
        (d) => fmt.dateTime(d.recordedAt),
        { size: 170 },
      ),
    ],
    [t, fmt],
  );
  return (
    <SimpleTable<DeltaView>
      aria-label={label}
      columns={columns}
      data={deltas}
      getRowId={(d) => d.cessionId}
      emptyState={
        <EmptyState
          kind="first-use"
          headingLevel={4}
          illustration={<></>}
          headline={t('cessions.exceptions.noDeltas')}
        />
      }
    />
  );
}
