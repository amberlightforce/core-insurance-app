import { FilePlus2 } from 'lucide-react';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import type { JobListItem } from '../../api/types';
import {
  Button,
  Select,
  TextField,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../design-system';
import { partyDisplayName } from '../policy/api';
import { useParty } from '../party/api';
import { PageHeader, Section } from '../staff/PageHeader';
import { QueryView } from '../staff/QueryView';
import { SimpleTable } from '../staff/SimpleTable';
import { useFormat } from '../staff/useFormat';
import { JobStatePill } from './JobStatePill';
import { useQuoteList, type QuoteListFilter } from './jobsApi';
import { QuoteActions } from './QuoteActions';
import styles from './Quotes.module.css';

const states = ['DRAFT', 'QUOTED', 'BOUND', 'NOT_TAKEN', 'EXPIRED', 'DECLINED', 'WITHDRAWN'];

function HolderName({ partyId }: { partyId: string | undefined }) {
  return partyId ? <PartyName partyId={partyId} /> : <span aria-hidden="true">—</span>;
}

function PartyName({ partyId }: { partyId: string }) {
  const { data } = useParty(partyId);
  return <span>{data ? partyDisplayName(data.party) : partyId.slice(0, 8)}</span>;
}

/** `/policies/quotes`: new-business quote jobs (pol.Job.list) with the lifecycle actions on every row. */
export function QuotesListPage() {
  const { t } = useTranslation('quote');
  const fmt = useFormat();
  const navigate = useNavigate();
  const [state, setState] = useState<string>('ALL');
  const [producer, setProducer] = useState('');
  const [product, setProduct] = useState('');
  const [filter, setFilter] = useState<QuoteListFilter>({});
  const query = useQuoteList(filter);
  const items = useMemo(() => query.data?.pages.flatMap((p) => p.items) ?? [], [query.data]);

  const columns = useMemo<DataColumn<JobListItem>[]>(
    () => [
      identifierColumn<JobListItem>('number', t('quotes.columns.number'), (r) => r.jobNumber, {
        size: 150,
      }),
      statusColumn<JobListItem>(
        'state',
        t('quotes.columns.state'),
        (r) => r.state,
        (r) => (r.state ? <JobStatePill state={r.state} /> : <span aria-hidden="true">—</span>),
        { size: 140 },
      ),
      statusColumn<JobListItem>(
        'holder',
        t('quotes.columns.holder'),
        (r) => r.policyholderPartyId,
        (r) => <HolderName partyId={r.policyholderPartyId} />,
        { size: 200 },
      ),
      textColumn<JobListItem>('product', t('quotes.columns.product'), (r) => r.productCode, {
        size: 120,
      }),
      textColumn<JobListItem>(
        'version',
        t('quotes.columns.version'),
        (r) => (r.currentVersionNo === undefined ? null : `v${String(r.currentVersionNo)}`),
        { size: 80 },
      ),
      textColumn<JobListItem>('total', t('quotes.columns.total'), (r) => fmt.money(r.total), {
        size: 120,
      }),
      textColumn<JobListItem>(
        'created',
        t('quotes.columns.created'),
        (r) => fmt.date(r.createdAt),
        {
          size: 110,
        },
      ),
      statusColumn<JobListItem>(
        'actions',
        t('quotes.columns.actions'),
        () => '',
        (r) =>
          r.jobId && r.state ? (
            <QuoteActions
              job={{
                jobId: r.jobId,
                jobNumber: r.jobNumber,
                state: r.state,
                currentVersionNo: r.currentVersionNo ?? 1,
                recordVersion: r.recordVersion,
              }}
            />
          ) : null,
        { size: 300, enableSorting: false },
      ),
    ],
    [t, fmt],
  );

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        title={t('quotes.list.title')}
        overline={t('quotes.overline')}
        description={t('quotes.list.lead')}
        actions={
          <Button
            variant="primary"
            icon={FilePlus2}
            onPress={() => {
              void navigate('/policies/quotes/new');
            }}
          >
            {t('quotes.list.newQuote')}
          </Button>
        }
      />
      <Section title={t('quotes.list.filters')}>
        <form
          noValidate
          className={styles.filters}
          onSubmit={(event) => {
            event.preventDefault();
            setFilter({
              ...(state !== 'ALL' ? { state } : {}),
              ...(producer.trim() ? { producerCode: producer.trim() } : {}),
              ...(product.trim() ? { productCode: product.trim() } : {}),
            });
          }}
        >
          <Select
            label={t('quotes.filters.state')}
            value={state}
            onChange={(v) => {
              setState(v ?? 'ALL');
            }}
            options={[
              { id: 'ALL', label: t('quotes.filters.allStates') },
              ...states.map((s) => ({ id: s, label: t(`quotes.states.${s}`) })),
            ]}
          />
          <TextField
            label={t('quotes.filters.producer')}
            mono
            value={producer}
            onChange={setProducer}
          />
          <TextField
            label={t('quotes.filters.product')}
            mono
            value={product}
            onChange={setProduct}
          />
          <Button type="submit" variant="primary">
            {t('quotes.filters.apply')}
          </Button>
        </form>
      </Section>
      <Section title={t('quotes.list.results')} count={items.length}>
        <QueryView query={query}>
          {() => (
            <>
              <SimpleTable<JobListItem>
                aria-label={t('quotes.list.table')}
                columns={columns}
                data={items}
                getRowId={(r) => r.jobId ?? ''}
                getRowLabel={(r) => r.jobNumber ?? ''}
                onOpen={(r) => {
                  if (r.jobId) void navigate(`/policies/quotes/${r.jobId}`);
                }}
                emptyState={<p className="ds-caption">{t('quotes.list.empty')}</p>}
              />
              {query.hasNextPage ? (
                <div className={styles.more}>
                  <Button
                    variant="secondary"
                    isDisabled={query.isFetchingNextPage}
                    onPress={() => {
                      void query.fetchNextPage();
                    }}
                  >
                    {t('quotes.list.more')}
                  </Button>
                </div>
              ) : null}
            </>
          )}
        </QueryView>
      </Section>
    </div>
  );
}
