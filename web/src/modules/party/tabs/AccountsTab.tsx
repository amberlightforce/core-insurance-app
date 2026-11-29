import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';

import type { AccountSearchItem } from '../../../api/types';
import {
  StatusPill,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import { usePartyAccounts } from './api';
import { PartyLink, TabEmpty } from './shared';

const semantics = { ACTIVE: 'success', PENDING: 'warning', WITHDRAWN: 'read-only' } as const;

/** Accounts and households the party holds or belongs to (pty.Account.search by party). */
export function AccountsTab({ partyId }: { partyId: string }) {
  const { t } = useTranslation('party');
  const query = usePartyAccounts(partyId);
  const columns = useMemo<DataColumn<AccountSearchItem>[]>(
    () => [
      identifierColumn<AccountSearchItem>(
        'number',
        t('tabs.accounts.columns.number'),
        (a) => a.accountNumber,
      ),
      textColumn<AccountSearchItem>('name', t('tabs.accounts.columns.name'), (a) => a.name ?? '—'),
      textColumn<AccountSearchItem>('type', t('tabs.accounts.columns.type'), (a) =>
        t(`tabs.accounts.type.${a.accountType}`),
      ),
      textColumn<AccountSearchItem>('role', t('tabs.accounts.columns.role'), (a) =>
        a.holderPartyId === partyId ? t('tabs.accounts.holder') : t('tabs.accounts.member'),
      ),
      {
        ...textColumn<AccountSearchItem>(
          'holder',
          t('tabs.accounts.columns.holder'),
          (a) => a.holderPartyId,
        ),
        cell: ({ row }) => <PartyLink partyId={row.original.holderPartyId} />,
      },
      textColumn<AccountSearchItem>('members', t('tabs.accounts.columns.members'), (a) =>
        String(a.memberCount),
      ),
      statusColumn<AccountSearchItem>(
        'status',
        t('tabs.columns.status'),
        (a) => a.status,
        (a) => (
          <StatusPill
            semantic={semantics[a.status]}
            text={t(`tabs.accounts.status.${a.status}`)}
            announceChanges={false}
          />
        ),
      ),
    ],
    [t, partyId],
  );
  return (
    <Section title={t('tabs.accounts.title')} count={query.data?.items.length}>
      <QueryView query={query}>
        {(page) => (
          <SimpleTable<AccountSearchItem>
            aria-label={t('tabs.accounts.title')}
            columns={columns}
            data={page.items}
            getRowId={(a) => a.accountId}
            emptyState={
              <TabEmpty title={t('tabs.accounts.emptyTitle')} body={t('tabs.accounts.emptyBody')} />
            }
          />
        )}
      </QueryView>
    </Section>
  );
}
