import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Button, Select, TextField } from '../../../design-system';
import { PartySearchPanel } from '../../party/PartySearchPanel';
import { usePolicySearch } from '../../policy/api';
import styles from './inbound.module.css';

export interface LinkChoice {
  /** MOD/Type/id as wrk.InboundDocument takes it. */
  ref: string;
  label: string;
}

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
type Kind = 'party' | 'policy' | 'claim';

/** Party, policy or claim to link a document to: party and policy are found by search, a claim by its id. */
export function LinkPicker({
  value,
  onChange,
  error,
}: {
  value: LinkChoice | null;
  onChange: (choice: LinkChoice | null) => void;
  error?: string | undefined;
}) {
  const { t } = useTranslation('work');
  const [kind, setKind] = useState<Kind>('policy');
  const [number, setNumber] = useState('');
  const [criteria, setCriteria] = useState<{ policyNumber: string } | null>(null);
  const [claimId, setClaimId] = useState('');
  const policies = usePolicySearch(criteria);
  const items = policies.data?.pages.flatMap((p) => p.items) ?? [];

  return (
    <div className={styles.picker}>
      <Select
        label={t('inbound.link.kind')}
        options={(['policy', 'party', 'claim'] as const).map((k) => ({
          id: k,
          label: t(`inbound.link.kinds.${k}`),
        }))}
        value={kind}
        onChange={(v) => {
          if (v) setKind(v as Kind);
        }}
      />
      {kind === 'party' ? (
        <PartySearchPanel
          pickOnClick
          label={t('inbound.link.partySearch')}
          onOpen={(party) => {
            onChange({ ref: `PTY/Party/${party.partyId}`, label: party.displayName });
          }}
        />
      ) : null}
      {kind === 'policy' ? (
        <div className={styles.pickerRow}>
          <TextField
            label={t('inbound.link.policyNumber')}
            mono
            value={number}
            onChange={setNumber}
          />
          <Button
            variant="secondary"
            onPress={() => {
              if (number.trim()) setCriteria({ policyNumber: number.trim() });
            }}
          >
            {t('inbound.link.search')}
          </Button>
        </div>
      ) : null}
      {kind === 'policy' && criteria ? (
        items.length === 0 && !policies.isPending ? (
          <p className={styles.muted}>{t('inbound.link.noPolicy')}</p>
        ) : (
          <ul className={styles.choices} aria-label={t('inbound.link.policyResults')}>
            {items.map((p) => (
              <li key={p.policyId}>
                <Button
                  variant="link"
                  onPress={() => {
                    onChange({ ref: `POL/Policy/${p.policyId}`, label: p.policyNumber });
                  }}
                >
                  {p.policyNumber}
                </Button>
              </li>
            ))}
          </ul>
        )
      ) : null}
      {kind === 'claim' ? (
        <div className={styles.pickerRow}>
          <TextField
            label={t('inbound.link.claimId')}
            helperText={t('inbound.link.claimIdHelp')}
            mono
            value={claimId}
            onChange={setClaimId}
          />
          <Button
            variant="secondary"
            isDisabled={!uuid.test(claimId.trim())}
            onPress={() => {
              onChange({ ref: `CLM/Claim/${claimId.trim()}`, label: claimId.trim() });
            }}
          >
            {t('inbound.link.use')}
          </Button>
        </div>
      ) : null}
      <p className={value ? styles.chosen : error ? styles.errorText : styles.muted} role="status">
        {value
          ? t('inbound.link.chosen', { label: value.label, ref: value.ref })
          : (error ?? t('inbound.link.none'))}
      </p>
    </div>
  );
}
