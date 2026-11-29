import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';

import type { RelationshipView } from '../../../api/types';
import {
  StatusPill,
  dateColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import { usePartyRelationships } from './api';
import { PartyLink, TabEmpty } from './shared';
import { useCodeLabel } from './labels';

const otherParty = (r: RelationshipView, partyId: string) =>
  r.fromPartyId === partyId ? r.toPartyId : r.fromPartyId;

/** Relationships from or to the party (pty.Relationship.query), with the other party as a link. */
export function RelationshipsTab({ partyId }: { partyId: string }) {
  const { t } = useTranslation('party');
  const query = usePartyRelationships(partyId);
  const typeLabel = useCodeLabel('relationship');
  const columns = useMemo<DataColumn<RelationshipView>[]>(
    () => [
      textColumn<RelationshipView>('type', t('tabs.relationships.columns.type'), (r) =>
        typeLabel(r.relationshipType),
      ),
      textColumn<RelationshipView>('direction', t('tabs.relationships.columns.direction'), (r) =>
        r.fromPartyId === partyId
          ? t('tabs.relationships.outgoing')
          : t('tabs.relationships.incoming'),
      ),
      {
        ...textColumn<RelationshipView>('other', t('tabs.relationships.columns.other'), (r) =>
          otherParty(r, partyId),
        ),
        cell: ({ row }) => <PartyLink partyId={otherParty(row.original, partyId)} />,
      },
      dateColumn<RelationshipView>('from', t('tabs.columns.from'), (r) => r.validPeriod.from),
      dateColumn<RelationshipView>('to', t('tabs.columns.to'), (r) => r.validPeriod.to),
      statusColumn<RelationshipView>(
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
    [t, typeLabel, partyId],
  );
  return (
    <Section title={t('tabs.relationships.title')} count={query.data?.items.length}>
      <QueryView query={query}>
        {(page) => (
          <SimpleTable<RelationshipView>
            aria-label={t('tabs.relationships.title')}
            columns={columns}
            data={page.items}
            getRowId={(r) => r.relationshipId}
            emptyState={
              <TabEmpty
                title={t('tabs.relationships.emptyTitle')}
                body={t('tabs.relationships.emptyBody')}
              />
            }
          />
        )}
      </QueryView>
    </Section>
  );
}
