import { useMemo } from 'react';
import { Link } from 'react-router';

import { EmptyState } from '../../../design-system';
import { useParty } from '../api';
import { partyName } from './labels';

/** Name of another party as a link to its file (pty.Party.get, cached per party); a short id until it loads. */
export function PartyLink({ partyId }: { partyId: string }) {
  const query = useParty(partyId);
  const label = useMemo(
    () => (query.data ? partyName(query.data.party) : partyId.slice(0, 8)),
    [query.data, partyId],
  );
  return <Link to={`/parties/${partyId}`}>{label}</Link>;
}

/** The empty state shared by the tabs. */
export function TabEmpty({ title, body }: { title: string; body?: string }) {
  return (
    <EmptyState
      kind="first-use"
      headingLevel={3}
      headline={title}
      {...(body ? { description: body } : {})}
    />
  );
}
