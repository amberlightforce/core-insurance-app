import { useTranslation } from 'react-i18next';

import type { PartyView } from '../../../api/types';

/** The party's display name (organisation name, else «given family»), as the view page shows it. */
export function partyName(party: PartyView): string {
  const native = party.names.find((n) => n.form === 'NATIVE') ?? party.names[0];
  if (!native) return party.partyNumber;
  return (
    native.organisationName ?? [native.familyName, native.givenNames].filter(Boolean).join(' ')
  );
}

/** Localised label of a catalogue code (role, relationship, purpose...): the code itself when it has no label. */
export function useCodeLabel(group: string) {
  const { t } = useTranslation('party');
  return (code: string) => t(`tabs.${group}.${code}`, { defaultValue: code });
}
