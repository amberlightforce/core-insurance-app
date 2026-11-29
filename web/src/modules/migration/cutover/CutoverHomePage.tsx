import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Banner, Button, EmptyState, Select, TextField } from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import staff from '../../staff/staff.module.css';
import { useMigrationCaller } from '../access';
import styles from '../Migration.module.css';
import { MigrationSubnav } from '../MigrationSubnav';
import { ProblemBanner } from '../ProblemBanner';
import { defaultScope } from '../reconciliation/api';
import { parseBatchIds } from './format';
import { planCutover, readRecentPlans, rememberPlan } from './api';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** Cut-over landing: plan a rehearsal or cut-over from batches, or open a plan planned before. */
export function CutoverHomePage() {
  const { t } = useTranslation('migration');
  const navigate = useNavigate();
  const { canWork } = useMigrationCaller();
  const { keyFor, release } = useIdempotencyKey();
  const [name, setName] = useState('');
  const [kind, setKind] = useState<string>('REHEARSAL');
  const [scope, setScope] = useState(defaultScope);
  const [batches, setBatches] = useState('');
  const [tried, setTried] = useState(false);
  const [recent] = useState(readRecentPlans);

  const plan = useMutation({
    mutationFn: ({ body, key }: { body: Parameters<typeof planCutover>[0]; key: string }) =>
      planCutover(body, key),
  });
  const ids = parseBatchIds(batches);
  const idsValid =
    ids.length > 0 && ids.every((x) => uuid.test(x)) && new Set(ids).size === ids.length;
  const valid = name.trim().length > 0 && scope.trim().length > 0 && idsValid;

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('cutover.title')}
        description={t('cutover.lead')}
      />
      <MigrationSubnav current="cutover" />
      <Section title={t('cutover.recentTitle')} count={recent.length}>
        {recent.length > 0 ? (
          <ul className={styles.timeline} aria-label={t('cutover.recentTitle')}>
            {recent.map((p) => (
              <li key={p.planId}>
                <LinkButton to={`/admin/migration/cutover/${p.planId}`}>{p.name}</LinkButton>
                <span className="ds-caption">
                  {t(`cutover.kind.${p.kind}`, { defaultValue: p.kind })}
                </span>
                <span className="ds-mono ds-caption">{p.planId}</span>
              </li>
            ))}
          </ul>
        ) : (
          <EmptyState kind="first-use" headingLevel={3} headline={t('cutover.noRecent')} />
        )}
      </Section>
      <Section title={t('cutover.planTitle')}>
        {canWork ? (
          <form
            className={styles.form}
            noValidate
            onSubmit={(event) => {
              event.preventDefault();
              setTried(true);
              if (!valid) return;
              const body = {
                name: name.trim(),
                kind,
                scope: scope.trim(),
                batchIds: ids,
              };
              plan.mutate(
                { body, key: keyFor(body) },
                {
                  onSuccess: (created) => {
                    release();
                    rememberPlan({
                      planId: created.planId,
                      name: created.name,
                      kind: created.kind,
                    });
                    void navigate(`/admin/migration/cutover/${created.planId}`);
                  },
                },
              );
            }}
          >
            <p className="ds-caption">{t('cutover.planHelp')}</p>
            <TextField
              label={t('cutover.name')}
              value={name}
              onChange={setName}
              errorMessage={tried && !name.trim() ? t('cutover.nameRequired') : undefined}
            />
            <Select
              label={t('cutover.kindLabel')}
              options={[
                {
                  id: 'REHEARSAL',
                  label: t('cutover.kind.REHEARSAL'),
                  description: t('cutover.kindRehearsalHelp'),
                },
                {
                  id: 'CUTOVER',
                  label: t('cutover.kind.CUTOVER'),
                  description: t('cutover.kindCutoverHelp'),
                },
              ]}
              value={kind}
              onChange={(v) => {
                setKind(v ?? 'REHEARSAL');
              }}
            />
            <TextField
              label={t('cutover.scope')}
              value={scope}
              onChange={setScope}
              helperText={t('cutover.scopeHelp')}
              errorMessage={tried && !scope.trim() ? t('cutover.scopeRequired') : undefined}
            />
            <TextField
              label={t('cutover.batches')}
              multiline
              minRows={3}
              value={batches}
              onChange={setBatches}
              helperText={t('cutover.batchesHelp')}
              errorMessage={tried && !idsValid ? t('cutover.batchesInvalid') : undefined}
            />
            <div className={styles.actions}>
              <Button type="submit" variant="commit" isLoading={plan.isPending}>
                {t('cutover.plan')}
              </Button>
            </div>
            {plan.isError ? <ProblemBanner error={plan.error} /> : null}
          </form>
        ) : (
          <Banner variant="info" live="none" title={t('recon.readOnly')}>
            {t('cutover.readOnlyHelp')}
          </Banner>
        )}
      </Section>
    </div>
  );
}
