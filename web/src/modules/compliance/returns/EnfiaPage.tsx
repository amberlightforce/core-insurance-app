import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  Banner,
  Button,
  Select,
  TextField,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import staff from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import styles from '../submissions/Submissions.module.css';
import { enfiaStatuses, useEnfia, type EnfiaConfirmationView } from './api';
import { EnfiaDialog, type EnfiaAction } from './EnfiaDialog';
import { LegalStatusPill, ProposalPill, ReturnStatusPill } from './StatusPills';

const ALL = 'ALL';

/** ENFIA confirmations: import the authority requests, propose matches, decide, transmit (decider is not transmitter). */
export function EnfiaPage() {
  const { t } = useTranslation('compliance');
  const fmt = useFormat();
  const [status, setStatus] = useState(ALL);
  const [refYear, setRefYear] = useState('');
  const [batch, setBatch] = useState('');
  const [action, setAction] = useState<EnfiaAction | null>(null);
  const query = useEnfia({
    status: status === ALL ? '' : status,
    referenceYear: refYear.trim(),
    batchId: batch.trim(),
  });

  const columns = useMemo<DataColumn<EnfiaConfirmationView>[]>(
    () => [
      textColumn<EnfiaConfirmationView>(
        'afm',
        t('returns.enfia.columns.afm'),
        (c) => c.taxpayerAfmMasked,
        {
          size: 130,
        },
      ),
      textColumn<EnfiaConfirmationView>(
        'property',
        t('returns.enfia.columns.property'),
        (c) => c.propertyId,
        {
          size: 150,
        },
      ),
      textColumn<EnfiaConfirmationView>(
        'year',
        t('returns.enfia.columns.year'),
        (c) => String(c.referenceYear),
        { size: 80 },
      ),
      statusColumn<EnfiaConfirmationView>(
        'status',
        t('returns.enfia.columns.status'),
        (c) => c.status,
        (c) => <ReturnStatusPill status={c.status} />,
        { size: 140 },
      ),
      statusColumn<EnfiaConfirmationView>(
        'proposal',
        t('returns.enfia.columns.proposal'),
        (c) => c.proposal,
        (c) => <ProposalPill proposal={c.proposal} />,
        { size: 130 },
      ),
      textColumn<EnfiaConfirmationView>(
        'policy',
        t('returns.enfia.columns.policy'),
        (c) => c.matchedPolicyNumber ?? c.declaredPolicyNumber ?? '—',
        { size: 150 },
      ),
      textColumn<EnfiaConfirmationView>(
        'cover',
        t('returns.enfia.columns.cover'),
        (c) =>
          c.coverDays !== undefined
            ? `${String(c.coverDays)} / ${String(c.requiredCoverDays ?? '—')}`
            : '—',
        { size: 110 },
      ),
      textColumn<EnfiaConfirmationView>(
        'decision',
        t('returns.enfia.columns.decision'),
        (c) => (c.decision ? t(`returns.enfia.proposal.${c.decision}`) : '—'),
        { size: 120 },
      ),
      statusColumn<EnfiaConfirmationView>(
        'legal',
        t('returns.columns.legal'),
        (c) => c.rulesLegalStatus,
        (c) => <LegalStatusPill status={c.rulesLegalStatus} />,
        { size: 150 },
      ),
      textColumn<EnfiaConfirmationView>(
        'due',
        t('returns.columns.due'),
        (c) => (c.dueDate ? fmt.date(c.dueDate) : '—'),
        { size: 120 },
      ),
    ],
    [t, fmt],
  );

  const rows = query.data?.items ?? [];
  const proposable = rows.filter((c) => c.status === 'IMPORTED' || c.status === 'PROPOSED');
  const decided = rows.filter((c) => c.status === 'DECIDED');

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('returns.overline')}
        title={t('returns.enfia.title')}
        description={t('returns.enfia.lead')}
        actions={
          <LinkButton variant="secondary" to="/compliance/returns">
            {t('returns.back')}
          </LinkButton>
        }
      />
      <Banner variant="warning" live="none" title={t('returns.unverifiedTitle')}>
        {t('returns.unverifiedBody')}
      </Banner>
      <Section
        title={t('returns.enfia.list.title')}
        family="brand"
        {...(query.data ? { count: rows.length } : {})}
      >
        <div className={styles.filters}>
          <Select
            label={t('returns.filter.status')}
            options={[
              { id: ALL, label: t('returns.filter.all') },
              ...enfiaStatuses.map((s) => ({ id: s, label: t(`returns.status.${s}`) })),
            ]}
            value={status}
            onChange={(v) => {
              if (v) setStatus(v);
            }}
          />
          <TextField label={t('returns.enfia.year')} mono value={refYear} onChange={setRefYear} />
          <TextField label={t('returns.enfia.batch')} mono value={batch} onChange={setBatch} />
        </div>
        <div className={styles.actions}>
          <Button
            variant="primary"
            onPress={() => {
              setAction({ kind: 'import' });
            }}
          >
            {t('returns.enfia.actions.import.button')}
          </Button>
          <Button
            variant="secondary"
            isDisabled={proposable.length === 0}
            onPress={() => {
              setAction({
                kind: 'propose',
                ids: proposable.map((c) => c.confirmationId),
                ...(batch.trim() ? { batchId: batch.trim() } : {}),
              });
            }}
          >
            {t('returns.enfia.actions.propose.button')}
          </Button>
          <Button
            variant="secondary"
            isDisabled={decided.length === 0}
            onPress={() => {
              setAction({ kind: 'transmit', ids: decided.map((c) => c.confirmationId) });
            }}
          >
            {t('returns.enfia.actions.transmit.button')}
          </Button>
        </div>
        <QueryView query={query}>
          {(page) => (
            <SimpleTable<EnfiaConfirmationView>
              aria-label={t('returns.enfia.list.title')}
              columns={columns}
              data={page.items}
              getRowId={(c) => c.confirmationId}
              getRowLabel={(c) => c.propertyId}
              onOpen={(c) => {
                if (c.status === 'IMPORTED' || c.status === 'PROPOSED')
                  setAction({ kind: 'decide', row: c });
              }}
              emptyState={<p className="ds-caption">{t('returns.enfia.list.empty')}</p>}
            />
          )}
        </QueryView>
        <p className="ds-caption">{t('returns.enfia.openHint')}</p>
      </Section>
      {action ? (
        <EnfiaDialog
          action={action}
          onClose={() => {
            setAction(null);
          }}
        />
      ) : null}
    </div>
  );
}
