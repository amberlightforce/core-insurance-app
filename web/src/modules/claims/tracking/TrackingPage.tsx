import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import {
  EmptyState,
  Select,
  StatusPill,
  TextField,
  statusColumn,
  textColumn,
  identifierColumn,
  type DataColumn,
} from '../../../design-system';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { ClaimStatusPill } from '../ClaimStatusPill';
import { useTrackings, type ClaimTrackingView } from './api';

/** The watch list (REQ-CLM-009): open claims by age, oldest first, with the large-loss and CAT flags. */
export function TrackingPage() {
  const { t } = useTranslation('claims');
  const fmt = useFormat();
  const navigate = useNavigate();
  const [status, setStatus] = useState<'OPEN' | 'CLOSED'>('OPEN');
  const [large, setLarge] = useState('ALL');
  const [claim, setClaim] = useState('');
  const [catCode, setCatCode] = useState('');
  const [minAge, setMinAge] = useState('');
  const age = /^\d{1,5}$/.test(minAge.trim()) ? Number(minAge.trim()) : undefined;
  const query = useTrackings({
    status,
    ...(claim.trim() ? { claim: claim.trim() } : {}),
    ...(catCode.trim() ? { catCode: catCode.trim().toUpperCase() } : {}),
    ...(large === 'LARGE' ? { largeLoss: true } : {}),
    ...(age !== undefined ? { minAgeDays: age } : {}),
  });

  const columns = useMemo<DataColumn<ClaimTrackingView>[]>(
    () => [
      identifierColumn<ClaimTrackingView>('claim', t('trk.columns.claim'), (r) => r.claimNumber, {
        size: 150,
      }),
      identifierColumn<ClaimTrackingView>(
        'policy',
        t('trk.columns.policy'),
        (r) => r.policyNumber,
        { size: 150 },
      ),
      statusColumn<ClaimTrackingView>(
        'status',
        t('trk.columns.status'),
        (r) => r.status,
        (r) => <ClaimStatusPill status={r.status} subStatus={r.subStatus} />,
        { size: 230 },
      ),
      textColumn<ClaimTrackingView>('milestone', t('trk.columns.milestone'), (r) => r.milestone),
      textColumn<ClaimTrackingView>('age', t('trk.columns.age'), (r) =>
        t('trk.days', { days: r.ageDays }),
      ),
      textColumn<ClaimTrackingView>('incurred', t('trk.columns.incurred'), (r) =>
        fmt.money(r.incurred),
      ),
      textColumn<ClaimTrackingView>('openReserve', t('trk.columns.openReserve'), (r) =>
        fmt.money(r.openReserve),
      ),
      statusColumn<ClaimTrackingView>(
        'flags',
        t('trk.columns.flags'),
        (r) => `${r.largeLoss ? 'L' : ''}${r.catEventCode ?? ''}`,
        (r) => (
          <span className={styles.row}>
            {r.largeLoss ? <StatusPill semantic="warning" text={t('trk.largeLoss')} /> : null}
            {r.catEventCode ? <StatusPill semantic="info" text={r.catEventCode} /> : null}
          </span>
        ),
      ),
    ],
    [t, fmt],
  );

  return (
    <div className={styles.page}>
      <PageHeader overline={t('trk.overline')} title={t('trk.title')} />
      <Section title={t('trk.filters')} meta={t('trk.meta')}>
        <div className={styles.grid}>
          <Select
            label={t('trk.status')}
            options={[
              { id: 'OPEN', label: t('trk.statuses.OPEN') },
              { id: 'CLOSED', label: t('trk.statuses.CLOSED') },
            ]}
            value={status}
            onChange={(v) => {
              if (v === 'OPEN' || v === 'CLOSED') setStatus(v);
            }}
          />
          <Select
            label={t('trk.size')}
            options={[
              { id: 'ALL', label: t('trk.sizes.ALL') },
              { id: 'LARGE', label: t('trk.sizes.LARGE') },
            ]}
            value={large}
            onChange={(v) => {
              setLarge(v ?? 'ALL');
            }}
          />
          <TextField label={t('trk.claimNumber')} mono value={claim} onChange={setClaim} />
          <TextField label={t('trk.catCode')} mono value={catCode} onChange={setCatCode} />
          <TextField
            label={t('trk.minAge')}
            inputMode="numeric"
            value={minAge}
            onChange={setMinAge}
            {...(minAge.trim() && age === undefined
              ? { errorMessage: t('trk.minAgeInvalid') }
              : {})}
          />
        </div>
      </Section>
      <Section title={t('trk.list')} meta={t('trk.listMeta')}>
        <QueryView query={query}>
          {(data) => (
            <SimpleTable<ClaimTrackingView>
              aria-label={t('trk.list')}
              columns={columns}
              data={(data.items ?? []).map((i) => i.trackingView)}
              getRowId={(r) => r.claimId}
              onOpen={(r) => {
                void navigate(`/claims/${r.claimId}`);
              }}
              emptyState={
                <EmptyState
                  kind="first-use"
                  headingLevel={3}
                  illustration={<></>}
                  headline={t('trk.emptyTitle')}
                  description={t('trk.emptyBody')}
                />
              }
            />
          )}
        </QueryView>
      </Section>
    </div>
  );
}
