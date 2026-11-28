import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import {
  EmptyState,
  Select,
  StatusPill,
  TextField,
  dateColumn,
  identifierColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { mandateStatuses, useMandates, type MandateStatus, type MandateView } from './mandateApi';

const mandatePill = {
  DRAFT: 'pending-approval',
  ACTIVE: 'success',
  CANCELLED: 'disabled',
} as const satisfies Record<MandateStatus, string>;

export function MandatePill({ status }: { status: MandateStatus }) {
  const { t } = useTranslation('billing');
  return (
    <StatusPill
      semantic={mandatePill[status]}
      text={t(`mandates.status.${status}`, { defaultValue: status })}
      announceChanges={false}
    />
  );
}

/** SEPA mandates (bil.Mandate.list): native and migrated mandates, IBAN masked, sequence type and first use. */
export function MandatesPage() {
  const { t } = useTranslation('billing');
  const navigate = useNavigate();
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState<string | null>(null);
  const query = useMandates({ search: search.trim(), status });

  const columns = useMemo<DataColumn<MandateView>[]>(
    () => [
      identifierColumn<MandateView>(
        'ref',
        t('mandates.columns.reference'),
        (r) => r.mandateReference,
      ),
      textColumn<MandateView>('iban', t('mandates.columns.iban'), (r) => r.maskedIban ?? '—'),
      textColumn<MandateView>('seq', t('mandates.columns.sequence'), (r) => r.sequenceType),
      dateColumn<MandateView>('signed', t('mandates.columns.signed'), (r) => r.signatureDate),
      dateColumn<MandateView>('used', t('mandates.columns.firstUsed'), (r) => r.firstUsedAt),
      textColumn<MandateView>('status', t('mandates.columns.status'), (r) =>
        t(`mandates.status.${r.status}`, { defaultValue: r.status }),
      ),
      textColumn<MandateView>('origin', t('mandates.columns.origin'), (r) =>
        t(`mandates.origin.${r.origin}`, { defaultValue: r.origin }),
      ),
    ],
    [t],
  );

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('mandates.title')}
        description={t('mandates.subtitle')}
        actions={
          <>
            <LinkButton variant="primary" to="/billing/mandates/new">
              {t('mandates.new')}
            </LinkButton>
            <LinkButton variant="secondary" to="/billing">
              {t('refunds.backToBilling')}
            </LinkButton>
          </>
        }
      />
      <Section title={t('mandates.listTitle')} family="plum" count={query.data?.items.length}>
        <div className={styles.grid}>
          <TextField label={t('mandates.search')} value={search} onChange={setSearch} />
          <Select
            label={t('mandates.filter')}
            options={[
              { id: 'ALL', label: t('mandates.allStatuses') },
              ...mandateStatuses.map((id) => ({ id, label: t(`mandates.status.${id}`) })),
            ]}
            value={status ?? 'ALL'}
            onChange={(v) => {
              setStatus(v && v !== 'ALL' ? v : null);
            }}
          />
        </div>
        <QueryView query={query}>
          {(page) => (
            <SimpleTable<MandateView>
              aria-label={t('mandates.listTitle')}
              columns={columns}
              data={page.items}
              getRowId={(r) => r.mandateId}
              onOpen={(r) => {
                void navigate(`/billing/mandates/${r.mandateId}`);
              }}
              emptyState={
                <EmptyState
                  kind="first-use"
                  headingLevel={3}
                  headline={t('mandates.emptyTitle')}
                  description={t('mandates.emptyBody')}
                />
              }
            />
          )}
        </QueryView>
      </Section>
    </div>
  );
}
