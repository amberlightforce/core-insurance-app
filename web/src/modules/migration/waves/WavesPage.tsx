import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Banner, Button, EmptyState, Select, TextField } from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { useMigrationCaller } from '../access';
import styles from '../Migration.module.css';
import { MigrationSubnav } from '../MigrationSubnav';
import { ProblemBanner } from '../ProblemBanner';
import { useSnapshots } from '../quality/api';
import { planWave, readRecentWaves, rememberWave } from './api';
import staff from '../../staff/staff.module.css';

const day = /^\d{4}-\d{2}-\d{2}$/;
const namePattern = /^[A-Za-z0-9._-]{1,100}$/;

/** Waves landing: plan a renewal-conversion wave from a staged snapshot, or open one planned before. */
export function WavesPage() {
  const { t } = useTranslation('migration');
  const navigate = useNavigate();
  const { canWork } = useMigrationCaller();
  const { keyFor, release } = useIdempotencyKey();
  const snapshots = useSnapshots();
  const [name, setName] = useState('');
  const [snapshotId, setSnapshotId] = useState<string | null>(null);
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [tried, setTried] = useState(false);
  const [recent] = useState(readRecentWaves);

  const plan = useMutation({
    mutationFn: ({ body, key }: { body: Parameters<typeof planWave>[0]; key: string }) =>
      planWave(body, key),
  });

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('waves.title')}
        description={t('waves.lead')}
      />
      <MigrationSubnav current="waves" />
      <Section title={t('waves.recentTitle')} count={recent.length}>
        {recent.length > 0 ? (
          <ul className={styles.timeline} aria-label={t('waves.recentTitle')}>
            {recent.map((w) => (
              <li key={w.waveId}>
                <LinkButton to={`/admin/migration/waves/${w.waveId}`}>{w.name}</LinkButton>
                <span className="ds-mono ds-caption">{w.waveId}</span>
              </li>
            ))}
          </ul>
        ) : (
          <EmptyState kind="first-use" headingLevel={3} headline={t('waves.noRecent')} />
        )}
      </Section>
      <Section title={t('waves.planTitle')}>
        {canWork ? (
          <QueryView query={snapshots}>
            {({ items }) => {
              const chosen = items.find((s) => s.snapshotId === snapshotId);
              const dates = day.test(from) && day.test(to) && from <= to;
              const valid = namePattern.test(name.trim()) && chosen && dates;
              return (
                <form
                  className={styles.form}
                  noValidate
                  onSubmit={(event) => {
                    event.preventDefault();
                    setTried(true);
                    if (!valid) return;
                    const body = {
                      name: name.trim(),
                      source: chosen.source,
                      snapshot: chosen.snapshot,
                      windowFrom: from,
                      windowTo: to,
                    };
                    plan.mutate(
                      { body, key: keyFor(body) },
                      {
                        onSuccess: (wave) => {
                          release();
                          rememberWave({ waveId: wave.waveId, name: wave.name });
                          void navigate(`/admin/migration/waves/${wave.waveId}`);
                        },
                      },
                    );
                  }}
                >
                  <p className="ds-caption">{t('waves.planHelp')}</p>
                  <TextField
                    label={t('waves.name')}
                    value={name}
                    onChange={setName}
                    helperText={t('waves.nameHelp')}
                    errorMessage={
                      tried && !namePattern.test(name.trim()) ? t('waves.nameInvalid') : undefined
                    }
                  />
                  <Select
                    label={t('waves.snapshot')}
                    options={items.map((s) => ({
                      id: s.snapshotId,
                      label: `${s.source} · ${s.snapshot}`,
                      description: t('waves.snapshotMeta', {
                        version: s.version,
                        count: s.recordCount,
                        status: s.status,
                      }),
                    }))}
                    value={snapshotId}
                    onChange={setSnapshotId}
                    errorMessage={tried && !chosen ? t('waves.snapshotRequired') : undefined}
                  />
                  <div className={styles.inline}>
                    <TextField
                      label={t('waves.windowFrom')}
                      value={from}
                      onChange={setFrom}
                      helperText={t('waves.dateHelp')}
                      errorMessage={tried && !day.test(from) ? t('waves.dateInvalid') : undefined}
                    />
                    <TextField
                      label={t('waves.windowTo')}
                      value={to}
                      onChange={setTo}
                      helperText={t('waves.dateHelp')}
                      errorMessage={
                        tried && (!day.test(to) || (day.test(from) && from > to))
                          ? t('waves.dateInvalid')
                          : undefined
                      }
                    />
                  </div>
                  <div className={styles.actions}>
                    <Button type="submit" variant="commit" isLoading={plan.isPending}>
                      {t('waves.plan')}
                    </Button>
                  </div>
                  {plan.isError ? <ProblemBanner error={plan.error} /> : null}
                </form>
              );
            }}
          </QueryView>
        ) : (
          <Banner variant="info" live="none" title={t('waves.readOnly')}>
            {t('waves.readOnlyHelp')}
          </Banner>
        )}
      </Section>
    </div>
  );
}
