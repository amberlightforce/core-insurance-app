import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  EmptyState,
  KpiTile,
  Select,
  StatusPill,
  TextField,
  Checkbox,
  announce,
  identifierColumn,
  statusColumn,
  textColumn,
  toast,
  type DataColumn,
} from '../../../design-system';
import { problemOf } from '../../staff/problem';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import staff from '../../staff/staff.module.css';
import { useMigrationCaller } from '../access';
import { CommandDialog } from '../CommandDialog';
import styles from '../Migration.module.css';
import { MigrationSubnav } from '../MigrationSubnav';
import { ProblemBanner } from '../ProblemBanner';
import {
  useFindings,
  useRunProfile,
  useSnapshots,
  useWaive,
  type DqFinding,
  type DqObjectProfile,
} from './api';

const all = 'ALL';
const day = /^\d{4}-\d{2}-\d{2}$/;

function isoIn(days: number): string {
  const d = new Date();
  d.setDate(d.getDate() + days);
  return d.toISOString().slice(0, 10);
}

interface ProfileRow {
  objectType: string;
  field: string;
  present: number;
  nullRate: string;
  distinct: number;
  range: string;
}

/** Data quality: profile a staged snapshot, read the findings of its latest run, waive a finding (data steward). */
export function QualityPage() {
  const { t } = useTranslation('migration');
  const { canWork, canWaive } = useMigrationCaller();
  const { keyFor, release } = useIdempotencyKey();
  const snapshots = useSnapshots();
  const [snapshotId, setSnapshotId] = useState<string | null>(null);
  const [severity, setSeverity] = useState(all);
  const [ruleCode, setRuleCode] = useState(all);
  const [objectType, setObjectType] = useState(all);
  const [includeWaived, setIncludeWaived] = useState(true);
  const [waiving, setWaiving] = useState<DqFinding | null>(null);
  const [reason, setReason] = useState('');
  const [expires, setExpires] = useState(isoIn(90));
  const [tried, setTried] = useState(false);

  const profile = useRunProfile();
  const waive = useWaive();
  const items = snapshots.data?.items;
  // The first active snapshot is chosen on arrival; the user can pick any other.
  const effectiveId = snapshotId ?? items?.find((s) => s.status === 'ACTIVE')?.snapshotId ?? null;
  const findings = useFindings(effectiveId, {
    severity: severity === all ? '' : severity,
    ruleCode: ruleCode === all ? '' : ruleCode,
    objectType: objectType === all ? '' : objectType,
    includeWaived,
  });
  const noRun = findings.isError && problemOf(findings.error).status === 404;

  const columns = useMemo<DataColumn<DqFinding>[]>(
    () => [
      identifierColumn<DqFinding>('rule', t('quality.columns.rule'), (f) => f.ruleCode, {
        size: 170,
      }),
      statusColumn<DqFinding>(
        'severity',
        t('quality.columns.severity'),
        (f) => f.severity,
        (f) => (
          <StatusPill
            semantic={f.severity === 'ERROR' ? 'error' : 'warning'}
            text={t(`quality.severity.${f.severity}`)}
            announceChanges={false}
          />
        ),
        { size: 120 },
      ),
      textColumn<DqFinding>('type', t('quality.columns.type'), (f) => f.objectType, { size: 100 }),
      identifierColumn<DqFinding>('key', t('quality.columns.key'), (f) => f.legacyKey, {
        size: 130,
      }),
      textColumn<DqFinding>('field', t('quality.columns.field'), (f) => f.field ?? '—', {
        size: 120,
      }),
      textColumn<DqFinding>('message', t('quality.columns.message'), (f) => f.message, {
        size: 380,
      }),
      statusColumn<DqFinding>(
        'status',
        t('quality.columns.status'),
        (f) => f.status,
        (f) => (
          <StatusPill
            semantic={f.status === 'OPEN' ? 'info' : 'disabled'}
            text={
              f.status === 'WAIVED' && f.waivedUntil
                ? t('quality.waivedUntil', { date: f.waivedUntil })
                : t(`quality.status.${f.status}`)
            }
            announceChanges={false}
          />
        ),
        { size: 190 },
      ),
      statusColumn<DqFinding>(
        'actions',
        t('quality.columns.actions'),
        () => '',
        (f) =>
          canWaive && f.status === 'OPEN' ? (
            <Button
              variant="ghost"
              aria-label={t('quality.waiveFor', { key: f.legacyKey, rule: f.ruleCode })}
              onPress={() => {
                waive.reset();
                setReason('');
                setTried(false);
                setExpires(isoIn(90));
                setWaiving(f);
              }}
            >
              {t('quality.waive')}
            </Button>
          ) : null,
        { size: 110 },
      ),
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [t, canWaive],
  );

  const run = (snapshot: string) => {
    const key = keyFor({ snapshot });
    profile.mutate(
      { snapshotId: snapshot, key },
      {
        onSuccess: (r) => {
          release();
          announce(t('quality.done.profile'));
          toast.success({
            title: t('quality.done.profile'),
            description: t('quality.runSummary', {
              errors: r.errorCount,
              warnings: r.warningCount,
            }),
          });
        },
      },
    );
  };

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('quality.title')}
        description={t('quality.lead')}
      />
      <MigrationSubnav current="quality" />
      <QueryView query={snapshots}>
        {({ items: list }) =>
          list.length === 0 ? (
            <EmptyState kind="first-use" headline={t('quality.noSnapshots')} />
          ) : (
            <>
              <Section title={t('quality.snapshotTitle')}>
                <div className={styles.inline}>
                  <Select
                    label={t('quality.snapshot')}
                    options={list.map((s) => ({
                      id: s.snapshotId,
                      label: `${s.source} · ${s.snapshot} v${String(s.version)}`,
                      description: t('quality.snapshotMeta', {
                        count: s.recordCount,
                        status: t(`quality.snapshotStatus.${s.status}`),
                      }),
                    }))}
                    value={effectiveId}
                    onChange={(v) => {
                      setSnapshotId(v);
                      profile.reset();
                    }}
                  />
                  {canWork && effectiveId ? (
                    <Button
                      variant="primary"
                      isLoading={profile.isPending}
                      onPress={() => {
                        run(effectiveId);
                      }}
                    >
                      {t('quality.run')}
                    </Button>
                  ) : null}
                </div>
                {profile.isError ? <ProblemBanner error={profile.error} /> : null}
              </Section>

              {noRun ? (
                <Section title={t('quality.findingsTitle')}>
                  <EmptyState kind="first-use" headingLevel={3} headline={t('quality.noRun')} />
                </Section>
              ) : (
                <QueryView query={findings}>
                  {({ run: dq, total, items: rows }) => {
                    const profileRows: ProfileRow[] = dq.profile.flatMap((p: DqObjectProfile) =>
                      p.fields.map((f) => ({
                        objectType: p.objectType,
                        field: f.field,
                        present: f.present,
                        nullRate: f.nullRate,
                        distinct: f.distinct,
                        range: f.min || f.max ? `${f.min ?? '—'} … ${f.max ?? '—'}` : '—',
                      })),
                    );
                    const rules = Object.keys(dq.findingsByRule);
                    const types = dq.profile.map((p) => p.objectType);
                    return (
                      <>
                        <Section
                          title={t('quality.runTitle')}
                          meta={t('quality.runMeta', {
                            version: dq.ruleSetVersion,
                            by: dq.runBy,
                          })}
                        >
                          <div className={styles.grid2}>
                            <KpiTile label={t('quality.records')} value={dq.recordCount} />
                            <KpiTile label={t('quality.errors')} value={dq.errorCount} />
                            <KpiTile label={t('quality.warnings')} value={dq.warningCount} />
                          </div>
                          <ul className={styles.counts} aria-label={t('quality.byRule')}>
                            {rules.map((r) => (
                              <li key={r}>
                                <span className="ds-mono">{r}</span>{' '}
                                <strong>{dq.findingsByRule[r]}</strong>
                              </li>
                            ))}
                          </ul>
                        </Section>
                        <Section title={t('quality.profileTitle')} count={profileRows.length}>
                          <div className={styles.scroll}>
                            <SimpleTable<ProfileRow>
                              aria-label={t('quality.profileTitle')}
                              data={profileRows}
                              getRowId={(r) => `${r.objectType}.${r.field}`}
                              getRowLabel={(r) => `${r.objectType}.${r.field}`}
                              columns={[
                                textColumn<ProfileRow>(
                                  'type',
                                  t('quality.profile.type'),
                                  (r) => r.objectType,
                                  { size: 110 },
                                ),
                                identifierColumn<ProfileRow>(
                                  'field',
                                  t('quality.profile.field'),
                                  (r) => r.field,
                                  { size: 150 },
                                ),
                                textColumn<ProfileRow>(
                                  'present',
                                  t('quality.profile.present'),
                                  (r) => String(r.present),
                                  { size: 100 },
                                ),
                                textColumn<ProfileRow>(
                                  'nulls',
                                  t('quality.profile.nullRate'),
                                  (r) => r.nullRate,
                                  { size: 110 },
                                ),
                                textColumn<ProfileRow>(
                                  'distinct',
                                  t('quality.profile.distinct'),
                                  (r) => String(r.distinct),
                                  { size: 100 },
                                ),
                                textColumn<ProfileRow>(
                                  'range',
                                  t('quality.profile.range'),
                                  (r) => r.range,
                                  { size: 260 },
                                ),
                              ]}
                            />
                          </div>
                        </Section>
                        <Section title={t('quality.findingsTitle')} count={total}>
                          {!canWaive ? (
                            <Banner
                              variant="info"
                              live="none"
                              title={t('quality.waiveOnlySteward')}
                            >
                              {t('quality.waiveOnlyStewardHelp')}
                            </Banner>
                          ) : null}
                          <div className={styles.inline}>
                            <Select
                              label={t('quality.filter.severity')}
                              options={[
                                { id: all, label: t('quality.filter.all') },
                                { id: 'ERROR', label: t('quality.severity.ERROR') },
                                { id: 'WARNING', label: t('quality.severity.WARNING') },
                              ]}
                              value={severity}
                              onChange={(v) => {
                                setSeverity(v ?? all);
                              }}
                            />
                            <Select
                              label={t('quality.filter.rule')}
                              options={[
                                { id: all, label: t('quality.filter.all') },
                                ...rules.map((r) => ({ id: r, label: r })),
                              ]}
                              value={ruleCode}
                              onChange={(v) => {
                                setRuleCode(v ?? all);
                              }}
                            />
                            <Select
                              label={t('quality.filter.type')}
                              options={[
                                { id: all, label: t('quality.filter.all') },
                                ...types.map((x) => ({ id: x, label: x })),
                              ]}
                              value={objectType}
                              onChange={(v) => {
                                setObjectType(v ?? all);
                              }}
                            />
                            <Checkbox isSelected={includeWaived} onChange={setIncludeWaived}>
                              {t('quality.filter.waived')}
                            </Checkbox>
                          </div>
                          <div className={styles.scroll}>
                            <SimpleTable<DqFinding>
                              aria-label={t('quality.findingsTitle')}
                              columns={columns}
                              data={rows}
                              getRowId={(f) => f.findingId}
                              getRowLabel={(f) => `${f.legacyKey} ${f.ruleCode}`}
                              emptyState={
                                <EmptyState
                                  kind="first-use"
                                  headingLevel={3}
                                  headline={t('quality.noFindings')}
                                />
                              }
                            />
                          </div>
                        </Section>
                      </>
                    );
                  }}
                </QueryView>
              )}
            </>
          )
        }
      </QueryView>

      {waiving ? (
        <CommandDialog
          title={t('quality.waiveTitle')}
          lead={t('quality.waiveLead', { key: waiving.legacyKey, rule: waiving.ruleCode })}
          submitLabel={t('quality.waiveSubmit')}
          tone="warning"
          isBusy={waive.isPending}
          error={waive.error}
          onClose={() => {
            setWaiving(null);
          }}
          onSubmit={() => {
            setTried(true);
            if (!reason.trim() || !day.test(expires) || expires > isoIn(366)) return;
            const body = {
              findingId: waiving.findingId,
              reason: reason.trim(),
              expiresOn: expires,
            };
            waive.mutate(
              { body, key: keyFor(body) },
              {
                onSuccess: () => {
                  release();
                  setWaiving(null);
                  announce(t('quality.done.waive'));
                  toast.success({ title: t('quality.done.waive'), description: waiving.legacyKey });
                },
              },
            );
          }}
        >
          <TextField
            label={t('quality.reason')}
            multiline
            minRows={2}
            value={reason}
            onChange={setReason}
            errorMessage={tried && !reason.trim() ? t('quality.reasonRequired') : undefined}
          />
          <TextField
            label={t('quality.expires')}
            value={expires}
            onChange={setExpires}
            helperText={t('quality.expiresHelp')}
            errorMessage={
              tried && (!day.test(expires) || expires > isoIn(366))
                ? t('quality.expiresInvalid')
                : undefined
            }
          />
        </CommandDialog>
      ) : null}
    </div>
  );
}
