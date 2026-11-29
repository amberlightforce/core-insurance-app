import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';

import type { PartyRoleView } from '../../../api/types';
import {
  StatusPill,
  dateColumn,
  textColumn,
  statusColumn,
  type DataColumn,
} from '../../../design-system';
import { Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import { usePartyRoles } from './api';
import { TabEmpty } from './shared';
import { useCodeLabel } from './labels';

/** Where a context object lives in the UI (policy and claim files); other objects show as text. */
function contextLink(ref: PartyRoleView['contextRef']): string | null {
  if (!ref) return null;
  if (ref.module === 'POL' && ref.type === 'Policy') return `/policies/${ref.id}`;
  if (ref.module === 'CLM' && ref.type === 'Claim') return `/claims/${ref.id}`;
  return null;
}

/** Roles of the party (pty.PartyRole.query): type, the object the role is held in, and its period. */
export function RolesTab({ partyId }: { partyId: string }) {
  const { t } = useTranslation('party');
  const query = usePartyRoles(partyId);
  const roleLabel = useCodeLabel('role');
  const columns = useMemo<DataColumn<PartyRoleView>[]>(
    () => [
      textColumn<PartyRoleView>('type', t('tabs.roles.columns.type'), (r) => roleLabel(r.roleType)),
      {
        ...textColumn<PartyRoleView>('context', t('tabs.roles.columns.context'), (r) =>
          r.contextRef ? `${r.contextRef.type} ${r.contextRef.id}` : null,
        ),
        cell: ({ row }) => {
          const ref = row.original.contextRef;
          if (!ref) return <span>{t('tabs.roles.partyLevel')}</span>;
          const to = contextLink(ref);
          const text = `${t(`tabs.contextType.${ref.type}`, { defaultValue: ref.type })} ${ref.id.slice(0, 8)}`;
          return to ? <Link to={to}>{text}</Link> : <span>{text}</span>;
        },
      },
      dateColumn<PartyRoleView>('from', t('tabs.columns.from'), (r) => r.validPeriod.from),
      dateColumn<PartyRoleView>('to', t('tabs.columns.to'), (r) => r.validPeriod.to),
      statusColumn<PartyRoleView>(
        'status',
        t('tabs.columns.status'),
        (r) => (r.validPeriod.to ? 'ended' : 'active'),
        (r) =>
          r.validPeriod.to ? (
            <StatusPill
              semantic="read-only"
              text={t('tabs.status.ended')}
              announceChanges={false}
            />
          ) : (
            <StatusPill semantic="success" text={t('tabs.status.active')} announceChanges={false} />
          ),
      ),
    ],
    [t, roleLabel],
  );
  return (
    <Section title={t('tabs.roles.title')} count={query.data?.items.length}>
      <QueryView query={query}>
        {(page) => (
          <SimpleTable<PartyRoleView>
            aria-label={t('tabs.roles.title')}
            columns={columns}
            data={page.items}
            getRowId={(r) => r.roleId}
            emptyState={
              <TabEmpty title={t('tabs.roles.emptyTitle')} body={t('tabs.roles.emptyBody')} />
            }
          />
        )}
      </QueryView>
    </Section>
  );
}
