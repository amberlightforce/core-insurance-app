import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import type { PolicySearchItem } from '../../../api/types';
import {
  Button,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { usePolicySearch } from '../../policy/api';
import { TermStatusPill } from '../../policy/TermStatusPill';
import { Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import { useFormat } from '../../staff/useFormat';
import { TabEmpty } from './shared';

/** Policies the party is the policyholder of (pol.Policy.searchByCriteria by `insuredPartyId`); a row opens the policy. */
export function PoliciesTab({ partyId }: { partyId: string }) {
  const { t } = useTranslation('party');
  const fmt = useFormat();
  const navigate = useNavigate();
  const criteria = useMemo(() => ({ insuredPartyId: partyId }), [partyId]);
  const search = usePolicySearch(criteria);
  const items = useMemo(() => search.data?.pages.flatMap((p) => p.items) ?? [], [search.data]);
  const columns = useMemo<DataColumn<PolicySearchItem>[]>(
    () => [
      identifierColumn<PolicySearchItem>(
        'number',
        t('tabs.policies.columns.number'),
        (p) => p.policyNumber,
      ),
      textColumn<PolicySearchItem>(
        'product',
        t('tabs.policies.columns.product'),
        (p) => p.productCode,
      ),
      statusColumn<PolicySearchItem>(
        'status',
        t('tabs.columns.status'),
        (p) => p.status ?? '',
        (p) => (p.status ? <TermStatusPill state={p.status} /> : <span aria-hidden="true">—</span>),
        { size: 170 },
      ),
      textColumn<PolicySearchItem>('from', t('tabs.columns.from'), (p) =>
        fmt.date(p.termPeriod?.from),
      ),
      textColumn<PolicySearchItem>('to', t('tabs.columns.to'), (p) => fmt.date(p.termPeriod?.to)),
    ],
    [t, fmt],
  );
  return (
    <Section title={t('tabs.policies.title')} count={search.data ? items.length : undefined}>
      <QueryView query={search}>
        {() => (
          <>
            <SimpleTable<PolicySearchItem>
              aria-label={t('tabs.policies.title')}
              columns={columns}
              data={items}
              getRowId={(p) => p.policyId}
              getRowLabel={(p) => p.policyNumber}
              onOpen={(p) => {
                void navigate(`/policies/${p.policyId}`);
              }}
              openOnClick
              emptyState={
                <TabEmpty
                  title={t('tabs.policies.emptyTitle')}
                  body={t('tabs.policies.emptyBody')}
                />
              }
            />
            {search.hasNextPage ? (
              <Button
                variant="secondary"
                isDisabled={search.isFetchingNextPage}
                onPress={() => {
                  void search.fetchNextPage();
                }}
              >
                {t('tabs.loadMore')}
              </Button>
            ) : null}
          </>
        )}
      </QueryView>
    </Section>
  );
}
