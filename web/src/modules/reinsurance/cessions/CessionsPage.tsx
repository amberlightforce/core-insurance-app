import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useSearchParams } from 'react-router';

import {
  Banner,
  Button,
  EmptyState,
  TextField,
  identifierColumn,
  moneyColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import staff from '../../staff/staff.module.css';
import styles from '../Reinsurance.module.css';
import { accountantRole, currentUser, hasRole, managerRole } from '../roles';
import { useRiFormat } from '../useRiFormat';
import {
  rerunCession,
  useCessionsByPolicy,
  usePreviewCessions,
  uuidPattern,
  type CessionItem,
  type RerunResult,
} from './api';
import { CommandDialog } from './CommandDialog';
import { PlanTable } from './tables';
import { shortId } from './shortId';

/**
 * Cessions by policy («Εκχωρήσεις», REQ-RI-002): the cession rows of a policy's terms, a dry-run preview of the
 * intake (shares, capacity, gaps) and a controlled rerun that writes only the deltas. The server enforces the
 * roles; the buttons are hidden for others.
 */
export function CessionsPage() {
  const { t } = useTranslation('reinsurance');
  const fmt = useRiFormat();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const policy = params.get('policy')?.trim() ?? '';
  const valid = uuidPattern.test(policy);
  const [draft, setDraft] = useState(policy);
  const [tried, setTried] = useState(false);
  const [rerunOpen, setRerunOpen] = useState(false);
  const { query, items } = useCessionsByPolicy(valid ? policy : null);
  const preview = usePreviewCessions();
  const roles = currentUser().roles;
  const canRerun = hasRole(roles, accountantRole) || hasRole(roles, managerRole);

  const columns = useMemo<DataColumn<CessionItem>[]>(
    () => [
      identifierColumn<CessionItem>(
        'cession',
        t('cessions.columns.cession'),
        (c) => shortId(c.intervals.cessionId),
        { size: 130 },
      ),
      identifierColumn<CessionItem>(
        'term',
        t('cessions.columns.term'),
        (c) => shortId(c.intervals.termId),
        { size: 120 },
      ),
      identifierColumn<CessionItem>(
        'treaty',
        t('cessions.columns.treaty'),
        (c) => shortId(c.shares.treatyId),
        { size: 120 },
      ),
      textColumn<CessionItem>(
        'year',
        t('cessions.columns.year'),
        (c) => String(c.intervals.contractYear),
        { size: 90 },
      ),
      textColumn<CessionItem>('mode', t('cessions.columns.mode'), (c) => c.shares.mode, {
        size: 140,
      }),
      moneyColumn<CessionItem>(
        'written',
        t('cessions.columns.written'),
        (c) => c.shares.writtenPremium,
        { size: 150, currency: 'EUR' },
      ),
      moneyColumn<CessionItem>('target', t('cessions.columns.target'), (c) => c.shares.target, {
        size: 150,
        currency: 'EUR',
      }),
      moneyColumn<CessionItem>(
        'before',
        t('cessions.columns.bookedBefore'),
        (c) => c.deltas.bookedBefore,
        { size: 150, currency: 'EUR' },
      ),
      moneyColumn<CessionItem>('delta', t('cessions.columns.delta'), (c) => c.deltas.delta, {
        size: 150,
        currency: 'EUR',
      }),
      textColumn<CessionItem>(
        'recorded',
        t('cessions.columns.recorded'),
        (c) => fmt.dateTime(c.deltas.recordedAt),
        { size: 170 },
      ),
    ],
    [t, fmt],
  );

  const apply = () => {
    setTried(true);
    const next = draft.trim();
    if (!uuidPattern.test(next)) return;
    preview.reset();
    setParams({ policy: next }, { replace: true });
  };

  const result = preview.data;
  const money = (amount: string) => fmt.money({ amount, currency: 'EUR' });

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('cessions.title')}
        description={t('cessions.lead')}
        actions={
          <LinkButton variant="secondary" to="/reinsurance/cession-exceptions">
            {t('cessions.openExceptions')}
          </LinkButton>
        }
      />
      <Section title={t('cessions.policy.section')} meta={t('cessions.policy.meta')}>
        <form
          className={styles.filters}
          onSubmit={(event) => {
            event.preventDefault();
            apply();
          }}
        >
          <TextField
            label={t('cessions.policy.label')}
            helperText={t('cessions.policy.hint')}
            value={draft}
            onChange={setDraft}
            autoComplete="off"
            spellCheck={false}
            errorMessage={
              tried && !uuidPattern.test(draft.trim()) ? t('cessions.policy.invalid') : undefined
            }
          />
          <Button type="submit" variant="primary">
            {t('cessions.policy.show')}
          </Button>
        </form>
      </Section>
      {valid ? (
        <>
          <Section
            title={t('cessions.list.section')}
            count={items.length}
            meta={t('cessions.list.meta')}
          >
            <div className={styles.filters}>
              <Button
                variant="secondary"
                isLoading={preview.isPending}
                onPress={() => {
                  preview.mutate({ policyId: policy });
                }}
              >
                {t('cessions.preview.run')}
              </Button>
              {canRerun ? (
                <Button
                  variant="secondary"
                  onPress={() => {
                    setRerunOpen(true);
                  }}
                >
                  {t('cessions.rerun.open')}
                </Button>
              ) : null}
            </div>
            <QueryView query={query} notFoundMessage={t('cessions.list.notFound')}>
              {() => (
                <>
                  {items.length === 0 ? (
                    <EmptyState
                      kind="first-use"
                      headingLevel={3}
                      illustration={<></>}
                      headline={t('cessions.list.emptyTitle')}
                      description={t('cessions.list.emptyBody')}
                    />
                  ) : (
                    <SimpleTable<CessionItem>
                      aria-label={t('cessions.list.section')}
                      columns={columns}
                      data={items}
                      getRowId={(c) => c.intervals.cessionId}
                      getRowLabel={(c) => shortId(c.intervals.cessionId)}
                      onOpen={(c) => {
                        void navigate(`/reinsurance/cessions/${c.intervals.cessionId}`);
                      }}
                    />
                  )}
                  {query.hasNextPage ? (
                    <div>
                      <Button
                        variant="secondary"
                        isLoading={query.isFetchingNextPage}
                        onPress={() => {
                          void query.fetchNextPage();
                        }}
                      >
                        {t('cessions.list.loadMore')}
                      </Button>
                    </div>
                  ) : null}
                </>
              )}
            </QueryView>
          </Section>
          {preview.isError ? (
            <ProblemBanner error={preview.error} title={t('cessions.preview.failed')} />
          ) : null}
          {result ? (
            <Section title={t('cessions.preview.section')} meta={t('cessions.preview.meta')}>
              <dl className={styles.tiles}>
                <Tile
                  label={t('cessions.preview.ceded')}
                  value={money(result.capacity.cededTarget)}
                />
                <Tile label={t('cessions.preview.booked')} value={money(result.capacity.booked)} />
                <Tile label={t('cessions.preview.toBook')} value={money(result.capacity.toBook)} />
                <Tile
                  label={t('cessions.preview.treaties')}
                  value={String(result.capacity.treaties)}
                />
              </dl>
              <PlanTable lines={result.shares} label={t('cessions.preview.section')} />
              {result.gaps.length > 0 ? (
                <Banner
                  variant="warning"
                  live="status"
                  title={t('cessions.preview.gapsTitle', { count: result.gaps.length })}
                >
                  <ul className={styles.sodNote}>
                    {result.gaps.map((gap) => (
                      <li key={`${gap.termId ?? ''}|${gap.coverageCode}|${gap.code}`}>
                        <strong>{gap.coverageCode}</strong> · {gap.code}
                        {gap.detail ? ` — ${gap.detail}` : ''}
                      </li>
                    ))}
                  </ul>
                </Banner>
              ) : (
                <p className={styles.note}>{t('cessions.preview.noGaps')}</p>
              )}
            </Section>
          ) : null}
        </>
      ) : null}
      {rerunOpen ? (
        <CommandDialog<RerunResult>
          title={t('cessions.rerun.title')}
          lead={t('cessions.rerun.lead')}
          submitLabel={t('cessions.rerun.submit')}
          failedTitle={t('cessions.rerun.failed')}
          doneMessage={t('cessions.rerun.done')}
          reasonLabel={t('cessions.reason')}
          reasonRequired
          dryRunnable
          run={({ reason, dryRun, key }) =>
            rerunCession({ scope: { policyId: policy }, reason }, dryRun, key)
          }
          renderPreview={(rerun) => (
            <PlanTable lines={rerun.preview} label={t('cessions.rerun.preview')} />
          )}
          onClose={() => {
            setRerunOpen(false);
          }}
        />
      ) : null}
    </div>
  );
}

function Tile({ label, value }: { label: string; value: string }) {
  return (
    <div className={styles.tile}>
      <dt className={styles.tileLabel}>{label}</dt>
      <dd className={styles.tileValue}>{value}</dd>
    </div>
  );
}
