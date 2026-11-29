import { UserPlus } from 'lucide-react';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import type { ProducerCodeSearchItem } from '../../api/types';
import {
  Button,
  DataTable,
  EmptyState,
  SearchField,
  Select,
  identifierColumn,
  textColumn,
  type DataColumn,
} from '../../design-system';
import { PageHeader } from '../staff/PageHeader';
import { ProblemBanner } from '../staff/ProblemBanner';
import styles from '../staff/staff.module.css';
import { useIntermediaries } from './api';
import { IntermediaryStatusPill } from './StatusBadge';

const statuses = ['ONBOARDING', 'ACTIVE', 'SUSPENDED', 'TERMINATED'] as const;
const noItems: ProducerCodeSearchItem[] = [];

/** Intermediaries: producer codes with their intermediary (search by name or code prefix, status filter). */
export function IntermediariesPage() {
  const { t } = useTranslation('intermediaries');
  const navigate = useNavigate();
  const [text, setText] = useState('');
  const [submitted, setSubmitted] = useState('');
  const [status, setStatus] = useState<string | null>(null);

  // A term that starts with a digit or contains no space and looks like a code searches by code; anything else by name.
  const criteria = useMemo(
    () =>
      /^[A-Za-z]{0,6}[-\d]/.test(submitted)
        ? { code: submitted, name: '' }
        : { code: '', name: submitted },
    [submitted],
  );
  const query = useIntermediaries(criteria);
  const items = useMemo(
    () =>
      (query.data?.items ?? noItems).filter((row) => !status || row.intermediaryStatus === status),
    [query.data, status],
  );

  const columns = useMemo<DataColumn<ProducerCodeSearchItem>[]>(
    () => [
      identifierColumn<ProducerCodeSearchItem>(
        'producerCode',
        t('list.columns.code'),
        (r) => r.producerCode,
        { size: 150 },
      ),
      textColumn<ProducerCodeSearchItem>(
        'name',
        t('list.columns.name'),
        (r) => r.intermediaryName,
        {
          size: 340,
        },
      ),
      textColumn<ProducerCodeSearchItem>('type', t('list.columns.type'), (r) =>
        t(`type.${r.intermediaryType}`, { defaultValue: r.intermediaryType }),
      ),
      {
        id: 'status',
        header: t('list.columns.status'),
        accessorFn: (r) => r.intermediaryStatus,
        meta: { label: t('list.columns.status') },
        cell: ({ row }) => <IntermediaryStatusPill status={row.original.intermediaryStatus} />,
      },
      {
        id: 'codeStatus',
        header: t('list.columns.codeStatus'),
        accessorFn: (r) => r.status,
        meta: { label: t('list.columns.codeStatus') },
        cell: ({ row }) => <IntermediaryStatusPill status={row.original.status} />,
      },
    ],
    [t],
  );

  const create = (
    <Button
      variant="primary"
      icon={UserPlus}
      onPress={() => {
        void navigate('/intermediaries/new');
      }}
    >
      {t('list.create')}
    </Button>
  );

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        title={t('list.title')}
        overline={t('overline')}
        description={t('list.lead')}
        actions={create}
      />
      <div className={styles.section}>
        <div className={styles.stack}>
          <div className={styles.row}>
            <SearchField
              label={t('list.search')}
              helperText={t('list.help')}
              value={text}
              onChange={setText}
              onSubmit={(value) => {
                setSubmitted(value.trim());
              }}
              onClear={() => {
                setText('');
                setSubmitted('');
              }}
              placeholder={t('list.placeholder')}
            />
            <Select
              label={t('list.statusFilter')}
              placeholder={t('list.allStatuses')}
              options={[
                { id: '', label: t('list.allStatuses') },
                ...statuses.map((s) => ({ id: s, label: t(`status.${s}`) })),
              ]}
              value={status ?? ''}
              onChange={(value) => {
                setStatus((value ?? '') === '' ? null : value);
              }}
            />
          </div>
          {query.isError ? (
            <ProblemBanner
              error={query.error}
              title={t('list.failed')}
              onRetry={() => {
                void query.refetch();
              }}
            />
          ) : (
            <DataTable<ProducerCodeSearchItem>
              searchable={false}
              aria-label={t('list.results')}
              columns={columns}
              data={items}
              getRowId={(r) => r.producerCode}
              getRowLabel={(r) => r.intermediaryName}
              isLoading={query.isPending}
              onOpen={(row) => {
                void navigate(`/intermediaries/${row.intermediaryId}`);
              }}
              emptyState={
                <EmptyState
                  kind="first-use"
                  headingLevel={2}
                  headline={t('list.emptyTitle')}
                  description={t('list.emptyBody')}
                  action={create}
                />
              }
            />
          )}
        </div>
      </div>
    </div>
  );
}
