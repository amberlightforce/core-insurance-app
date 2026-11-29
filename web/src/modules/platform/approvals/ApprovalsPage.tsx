import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import {
  Banner,
  Button,
  EmptyState,
  Select,
  Tabs,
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
import { historyStatuses, useApprovals, type ApprovalListItem, type ApprovalStatus } from './api';
import { ApprovalStatusPill } from './parts';
import { ageText, useTypeLabel } from './text';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function InboxTable({ status }: { status: ApprovalStatus }) {
  const { t } = useTranslation('platform');
  const fmt = useFormat();
  const navigate = useNavigate();
  const typeLabel = useTypeLabel();
  const query = useApprovals(status);

  const columns = useMemo<DataColumn<ApprovalListItem>[]>(
    () => [
      textColumn<ApprovalListItem>(
        'type',
        t('approvals.columns.type'),
        (r) => typeLabel(r.request.type),
        { size: 180 },
      ),
      identifierColumn<ApprovalListItem>(
        'subject',
        t('approvals.columns.subject'),
        (r) => `${r.request.objectRef.type} ${r.request.objectRef.id}`.slice(0, 30),
        { size: 200 },
      ),
      textColumn<ApprovalListItem>(
        'maker',
        t('approvals.columns.maker'),
        (r) => r.request.maker.id,
        { size: 110 },
      ),
      textColumn<ApprovalListItem>(
        'authority',
        t('approvals.columns.authority'),
        (r) =>
          r.request.authority.amount
            ? `${r.request.authority.type} · ${fmt.money(r.request.authority.amount)}`
            : r.request.authority.type,
        { size: 190 },
      ),
      textColumn<ApprovalListItem>(
        'age',
        t('approvals.columns.age'),
        (r) => ageText(t, r.request.requestedAt),
        { size: 90 },
      ),
      ...(status === 'PendingApproval'
        ? []
        : [
            statusColumn<ApprovalListItem>(
              'status',
              t('approvals.columns.status'),
              (r) => r.request.status,
              (r) => <ApprovalStatusPill status={r.request.status} />,
              { size: 130 },
            ),
          ]),
    ],
    [t, fmt, typeLabel, status],
  );

  return (
    <>
      <QueryView query={query}>
        {(page) =>
          page.items.length === 0 ? (
            <EmptyState
              kind="done"
              headingLevel={3}
              headline={t(
                status === 'PendingApproval'
                  ? 'approvals.empty.pendingTitle'
                  : 'approvals.empty.historyTitle',
              )}
              description={t(
                status === 'PendingApproval'
                  ? 'approvals.empty.pendingBody'
                  : 'approvals.empty.historyBody',
              )}
            />
          ) : (
            <SimpleTable<ApprovalListItem>
              aria-label={t('approvals.title')}
              columns={columns}
              data={page.items}
              getRowId={(r) => r.request.requestId}
              getRowLabel={(r) => `${typeLabel(r.request.type)} ${r.request.objectRef.id}`}
              openOnClick
              onOpen={(r) => {
                void navigate(`/admin/approvals/${r.request.requestId}`);
              }}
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
          {t('approvals.more')}
        </Button>
      ) : null}
    </>
  );
}

function History() {
  const { t } = useTranslation('platform');
  const [status, setStatus] = useState<ApprovalStatus>('Approved');
  return (
    <div className={staff.stack}>
      <Select
        label={t('approvals.filter.status')}
        options={historyStatuses.map((s) => ({ id: s, label: t(`approvals.status.${s}`) }))}
        value={status}
        onChange={(v) => {
          if (v) setStatus(v as ApprovalStatus);
        }}
      />
      <InboxTable status={status} />
    </div>
  );
}

function Mine() {
  const { t } = useTranslation('platform');
  const navigate = useNavigate();
  const [id, setId] = useState('');
  const [tried, setTried] = useState(false);
  const open = () => {
    setTried(true);
    if (uuid.test(id.trim())) void navigate(`/admin/approvals/${id.trim()}`);
  };
  return (
    <div className={staff.stack}>
      <Banner variant="info" title={t('approvals.mine.noteTitle')}>
        {t('approvals.mine.noteBody')}
      </Banner>
      <TextField
        label={t('approvals.mine.idLabel')}
        value={id}
        onChange={setId}
        onSubmit={open}
        {...(tried && !uuid.test(id.trim()) ? { errorMessage: t('approvals.mine.idInvalid') } : {})}
      />
      <div className={staff.actions}>
        <Button variant="secondary" onPress={open}>
          {t('approvals.mine.open')}
        </Button>
      </div>
    </div>
  );
}

/** SCR-PLT-APPROVALS: the maker-checker inbox of the caller's roles, the history of decided requests and a lookup of own requests. */
export function ApprovalsPage() {
  const { t } = useTranslation('platform');
  const pending = useApprovals('PendingApproval');
  const [tab, setTab] = useState('pending');
  const items = [
    {
      id: 'pending',
      label: t('approvals.tabs.pending'),
      ...(pending.data ? { count: pending.data.items.length } : {}),
    },
    { id: 'mine', label: t('approvals.tabs.mine') },
    { id: 'history', label: t('approvals.tabs.history') },
  ];
  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('approvals.overline')}
        title={t('approvals.title')}
        description={t('approvals.description')}
      />
      <Section title={t('approvals.section')} family="brand">
        <Tabs
          aria-label={t('approvals.tabs.label')}
          items={items}
          selectedKey={tab}
          onSelectionChange={setTab}
        >
          {(item) =>
            item.id === 'pending' ? (
              <InboxTable status="PendingApproval" />
            ) : item.id === 'mine' ? (
              <Mine />
            ) : (
              <History />
            )
          }
        </Tabs>
      </Section>
    </div>
  );
}
