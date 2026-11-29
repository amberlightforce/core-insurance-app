import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import type { ConsentQueryItem } from '../../../api/types';
import {
  Button,
  Checkbox,
  StatusPill,
  actionsColumn,
  announce,
  dateColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { PartyActionDialog } from '../PartyActionDialog';
import local from '../party.module.css';
import {
  resolvedPurposes,
  usePartyConsents,
  useResolvedPreferences,
  useWithdrawConsent,
} from './api';
import { TabEmpty } from './shared';
import { useCodeLabel } from './labels';

const semantics = { GRANTED: 'success', WITHDRAWN: 'read-only', OBJECTED: 'warning' } as const;

function WithdrawDialog({
  partyId,
  consent,
  onClose,
}: {
  partyId: string;
  consent: ConsentQueryItem;
  onClose: () => void;
}) {
  const { t } = useTranslation('party');
  const purposeLabel = useCodeLabel('purpose');
  const channelLabel = useCodeLabel('channel');
  const { keyFor, release } = useIdempotencyKey();
  const withdraw = useWithdrawConsent(partyId);
  const submit = async () => {
    const request = { partyId, purpose: consent.purpose, channel: consent.channel };
    try {
      await withdraw.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('tabs.consent.withdrawn'));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };
  return (
    <PartyActionDialog
      title={t('tabs.consent.withdrawTitle')}
      lead={t('tabs.consent.withdrawLead', {
        purpose: purposeLabel(consent.purpose),
        channel: channelLabel(consent.channel),
      })}
      submitLabel={t('tabs.consent.withdrawSubmit')}
      failedTitle={t('tabs.consent.withdrawFailed')}
      tone="danger"
      isBusy={withdraw.isPending}
      error={withdraw.isError ? withdraw.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    />
  );
}

function Preferences({ partyId }: { partyId: string }) {
  const { t } = useTranslation('party');
  const purposeLabel = useCodeLabel('purpose');
  const channelLabel = useCodeLabel('channel');
  const results = useResolvedPreferences(partyId);
  return (
    <Section title={t('tabs.consent.preferencesTitle')}>
      <p className={styles.muted}>{t('tabs.consent.preferencesLead')}</p>
      <ul className={local.list} aria-label={t('tabs.consent.preferencesTitle')}>
        {resolvedPurposes.map((purpose, index) => {
          const result = results[index];
          return (
            <li key={purpose} className={local.item}>
              <div className={local.itemText}>
                <span>{purposeLabel(purpose)}</span>
                {result?.data ? (
                  <span className={local.itemLabel}>
                    {t('tabs.consent.preferenceDetail', {
                      language: result.data.language.toUpperCase(),
                      medium: t(`tabs.medium.${result.data.medium}`, {
                        defaultValue: result.data.medium,
                      }),
                    })}
                  </span>
                ) : null}
              </div>
              <span>
                {result?.isPending
                  ? '…'
                  : result?.data
                    ? channelLabel(result.data.channel)
                    : t('tabs.consent.preferenceUnknown')}
              </span>
            </li>
          );
        })}
      </ul>
    </Section>
  );
}

/** Consents of the party (pty.Consent.query) with withdrawal, and the effective channel per purpose. */
export function ConsentTab({ partyId }: { partyId: string }) {
  const { t } = useTranslation('party');
  const [history, setHistory] = useState(false);
  const [withdrawing, setWithdrawing] = useState<ConsentQueryItem | null>(null);
  const query = usePartyConsents(partyId, history);
  const purposeLabel = useCodeLabel('purpose');
  const channelLabel = useCodeLabel('channel');
  const columns = useMemo<DataColumn<ConsentQueryItem>[]>(
    () => [
      textColumn<ConsentQueryItem>('purpose', t('tabs.consent.columns.purpose'), (c) =>
        purposeLabel(c.purpose),
      ),
      textColumn<ConsentQueryItem>('channel', t('tabs.consent.columns.channel'), (c) =>
        channelLabel(c.channel),
      ),
      statusColumn<ConsentQueryItem>(
        'state',
        t('tabs.columns.status'),
        (c) => c.state,
        (c) => (
          <StatusPill
            semantic={semantics[c.state]}
            text={t(`tabs.consent.state.${c.state}`)}
            announceChanges={false}
          />
        ),
      ),
      textColumn<ConsentQueryItem>('source', t('tabs.consent.columns.source'), (c) =>
        t(`tabs.source.${c.source}`, { defaultValue: c.source }),
      ),
      dateColumn<ConsentQueryItem>(
        'recorded',
        t('tabs.consent.columns.recorded'),
        (c) => c.recordedAt,
      ),
      actionsColumn<ConsentQueryItem>(t('tabs.consent.columns.actions'), (c) =>
        c.state === 'GRANTED' ? (
          <Button
            variant="danger-ghost"
            size="sm"
            aria-label={t('tabs.consent.withdrawLabel', {
              purpose: purposeLabel(c.purpose),
              channel: channelLabel(c.channel),
            })}
            onPress={() => {
              setWithdrawing(c);
            }}
          >
            {t('tabs.consent.withdraw')}
          </Button>
        ) : null,
      ),
    ],
    [t, purposeLabel, channelLabel],
  );
  return (
    <div className={styles.stack}>
      <Section
        title={t('tabs.consent.title')}
        count={query.data?.items.length}
        actions={
          <Checkbox isSelected={history} onChange={setHistory}>
            {t('tabs.consent.history')}
          </Checkbox>
        }
      >
        <QueryView query={query}>
          {(page) => (
            <SimpleTable<ConsentQueryItem>
              aria-label={t('tabs.consent.title')}
              columns={columns}
              data={page.items}
              getRowId={(c) => c.consentId}
              emptyState={
                <TabEmpty title={t('tabs.consent.emptyTitle')} body={t('tabs.consent.emptyBody')} />
              }
            />
          )}
        </QueryView>
      </Section>
      {query.isSuccess ? <Preferences partyId={partyId} /> : null}
      {withdrawing ? (
        <WithdrawDialog
          partyId={partyId}
          consent={withdrawing}
          onClose={() => {
            setWithdrawing(null);
          }}
        />
      ) : null}
    </div>
  );
}
