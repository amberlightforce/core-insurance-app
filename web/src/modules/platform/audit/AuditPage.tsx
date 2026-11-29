import { parseDate } from '@internationalized/date';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  Banner,
  Button,
  DatePicker,
  EmptyState,
  TextField,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import staff from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { AuditDrawer } from './AuditDrawer';
import { ExportCsv, VerifyChain } from './ChainPanel';
import {
  emptyFilters,
  filterProblem,
  useAuditQuery,
  type AuditFilters,
  type AuditItem,
} from './api';
import { OutcomePill } from './parts';

function Results({
  filters,
  onOpen,
}: {
  filters: AuditFilters;
  onOpen: (item: AuditItem) => void;
}) {
  const { t } = useTranslation('platform');
  const fmt = useFormat();
  const query = useAuditQuery(filters);
  const columns = useMemo<DataColumn<AuditItem>[]>(
    () => [
      textColumn<AuditItem>(
        'occurredAt',
        t('audit.columns.occurredAt'),
        (r) => fmt.dateTime(r.occurredAt),
        { size: 160 },
      ),
      textColumn<AuditItem>('actor', t('audit.columns.actor'), (r) => r.actorId, { size: 170 }),
      identifierColumn<AuditItem>('action', t('audit.columns.action'), (r) => r.operation, {
        size: 220,
      }),
      textColumn<AuditItem>(
        'object',
        t('audit.columns.object'),
        (r) => [r.objectType, r.objectNumber ?? r.objectId].filter(Boolean).join(' ') || '—',
        { size: 200 },
      ),
      statusColumn<AuditItem>(
        'outcome',
        t('audit.columns.outcome'),
        (r) => r.outcome,
        (r) => <OutcomePill outcome={r.outcome} />,
        { size: 150 },
      ),
      identifierColumn<AuditItem>(
        'correlationId',
        t('audit.columns.correlationId'),
        (r) => r.correlationId.slice(0, 12),
        { size: 130 },
      ),
    ],
    [t, fmt],
  );
  return (
    <>
      <QueryView query={query}>
        {(page) =>
          page.items.length === 0 ? (
            <EmptyState
              kind="filtered"
              headingLevel={3}
              headline={t('audit.empty.title')}
              description={t('audit.empty.body')}
            />
          ) : (
            <SimpleTable<AuditItem>
              aria-label={t('audit.results')}
              columns={columns}
              data={page.items}
              getRowId={(r) => r.auditId}
              getRowLabel={(r) => `${r.operation} ${r.occurredAt}`}
              openOnClick
              onOpen={onOpen}
            />
          )
        }
      </QueryView>
      {query.hasNextPage ? (
        <Button
          variant="secondary"
          isLoading={query.isFetchingNextPage}
          onPress={() => {
            void query.fetchNextPage();
          }}
        >
          {t('audit.more')}
        </Button>
      ) : null}
    </>
  );
}

/** SCR-PLT-AUDIT: the audit trail viewer: filters, keyset-paged records, a row drawer, chain verification and CSV export. */
export function AuditPage() {
  const { t } = useTranslation('platform');
  const [draft, setDraft] = useState<AuditFilters>(emptyFilters);
  const [applied, setApplied] = useState<AuditFilters>(emptyFilters);
  const [open, setOpen] = useState<AuditItem | null>(null);
  const problem = filterProblem(draft);
  const set = (key: keyof AuditFilters) => (value: string) => {
    setDraft((d) => ({ ...d, [key]: value }));
  };
  const day = (key: 'from' | 'to') => ({
    value: draft[key] ? parseDate(draft[key]) : null,
    onChange: (v: { toString: () => string } | null) => {
      set(key)(v ? v.toString() : '');
    },
  });
  const apply = () => {
    if (!problem) setApplied(draft);
  };

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('audit.overline')}
        title={t('audit.title')}
        description={t('audit.description')}
      />
      <Section title={t('audit.filters.title')} family="teal">
        <form
          noValidate
          className={staff.stack}
          aria-label={t('audit.filters.title')}
          onSubmit={(e) => {
            e.preventDefault();
            apply();
          }}
        >
          <div className={staff.row}>
            <TextField
              label={t('audit.filters.entityType')}
              value={draft.entityType}
              onChange={set('entityType')}
            />
            <TextField
              label={t('audit.filters.entityId')}
              value={draft.entityId}
              onChange={set('entityId')}
            />
            <TextField
              label={t('audit.filters.actor')}
              value={draft.actor}
              onChange={set('actor')}
            />
            <TextField
              label={t('audit.filters.action')}
              value={draft.action}
              onChange={set('action')}
            />
            <TextField
              label={t('audit.filters.correlationId')}
              value={draft.correlationId}
              onChange={set('correlationId')}
            />
          </div>
          <div className={staff.row}>
            <DatePicker label={t('audit.filters.from')} {...day('from')} />
            <DatePicker label={t('audit.filters.to')} {...day('to')} />
            <Button type="submit" variant="primary" isDisabled={problem !== null}>
              {t('audit.filters.apply')}
            </Button>
            <Button
              variant="secondary"
              onPress={() => {
                setDraft(emptyFilters);
                setApplied(emptyFilters);
              }}
            >
              {t('audit.filters.reset')}
            </Button>
          </div>
          {problem ? <Banner variant="warning" title={t(`audit.filters.${problem}`)} /> : null}
        </form>
      </Section>
      <Section title={t('audit.results')} family="brand">
        <Results filters={applied} onOpen={setOpen} />
      </Section>
      <Section title={t('audit.verify.title')} family="plum">
        <VerifyChain />
      </Section>
      <Section title={t('audit.export.title')} family="teal">
        <ExportCsv filters={applied} />
      </Section>
      {open ? (
        <AuditDrawer
          item={open}
          onClose={() => {
            setOpen(null);
          }}
        />
      ) : null}
    </div>
  );
}
