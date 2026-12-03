import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  hasAnyRole,
  permissionMatrixCheckerRoles,
  permissionMatrixMakerRoles,
} from '../../../auth/roles';
import { readSession } from '../../../dev-auth/devAuth';
import {
  Banner,
  Button,
  EmptyState,
  TextField,
  actionsColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { PageHeader, Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import { problemOf } from '../../staff/problem';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { readRecent, rememberRecent } from '../../staff/recent';
import { useFormat } from '../../staff/useFormat';
import {
  useCreateDraft,
  useMatrix,
  useMatrixDiff,
  useRunScenarios,
  useUpdateEntry,
  type MatrixDetail,
  type MatrixDiff,
  type MatrixEntry,
  type ScenarioInput,
  type ScenarioResult,
} from './api';
import { EntryDialog, RemoveDialog, ScenarioDialog, ScheduleDialog, SubmitDialog } from './Dialogs';
import { entryKey, iPrepared, isFinal, specificity } from './model';
import { LevelPill, OutcomePill, StatusBadge } from './parts';
import { useDim } from './useDim';
import matrixStyles from './Matrix.module.css';

const shortId = (id: string) => id.slice(-8);
const idPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const recentKind = 'matrixVersion';

/** Maker, checker and the wider read role of the signed-in user. This only hides controls; the API enforces roles. */
function useRoleFlags() {
  const roles = readSession()?.user.roles ?? [];
  return {
    maker: hasAnyRole(roles, permissionMatrixMakerRoles),
    checker: hasAnyRole(roles, permissionMatrixCheckerRoles),
  };
}

function changeCount(diff: MatrixDiff | null | undefined): number {
  return diff ? diff.added.length + diff.removed.length + diff.changed.length : 0;
}

function Facts({ detail }: { detail: MatrixDetail }) {
  const { t } = useTranslation('channels');
  const fmt = useFormat();
  const v = detail.version.matrix;
  const fact = (label: string, value: string) => (
    <div>
      <dt>{label}</dt>
      <dd>{value}</dd>
    </div>
  );
  return (
    <dl className={matrixStyles.summary}>
      {fact(t('matrix.facts.version'), `v${String(v.number)}`)}
      {fact(
        t('matrix.facts.createdBy'),
        `${v.createdBy.replace(/^USER:/, '')} · ${fmt.dateTime(v.createdAt)}`,
      )}
      {fact(
        t('matrix.facts.submittedBy'),
        v.submittedBy ? v.submittedBy.replace(/^USER:/, '') : '—',
      )}
      {fact(t('matrix.facts.approvedBy'), v.approvedBy ? v.approvedBy.replace(/^USER:/, '') : '—')}
      {fact(t('matrix.facts.effectiveFrom'), fmt.dateTime(v.effectiveFrom))}
    </dl>
  );
}

/** Draft, submitted by the maker, scheduled by a different checker (REQ-CHN-056..058). */
function Flow({ status }: { status: 'DRAFT' | 'SUBMITTED' | 'SCHEDULED' }) {
  const { t } = useTranslation('channels');
  const order = ['DRAFT', 'SUBMITTED', 'SCHEDULED'] as const;
  const at = order.indexOf(status);
  return (
    <ol className={matrixStyles.flow} aria-label={t('matrix.flow.title')}>
      {order.map((step, index) => (
        <li
          key={step}
          className={matrixStyles.flowStep}
          data-done={index < at ? 'true' : 'false'}
          {...(index === at ? { 'aria-current': 'step' as const } : {})}
        >
          <span className={matrixStyles.flowName}>{t(`matrix.flow.${step}`)}</span>
          <span className={matrixStyles.hint}>{t(`matrix.flow.${step}Who`)}</span>
        </li>
      ))}
    </ol>
  );
}

function EntryGrid({
  detail,
  editable,
  onEdit,
  onRemove,
}: {
  detail: MatrixDetail;
  editable: boolean;
  onEdit: (e: MatrixEntry) => void;
  onRemove: (e: MatrixEntry) => void;
}) {
  const { t } = useTranslation('channels');
  const fmt = useFormat();
  const dim = useDim();
  const rows = useMemo(
    () =>
      [...detail.version.entries].sort(
        (a, b) => specificity(b) - specificity(a) || entryKey(a).localeCompare(entryKey(b)),
      ),
    [detail],
  );
  const columns = useMemo<DataColumn<MatrixEntry>[]>(
    () => [
      textColumn<MatrixEntry>(
        'transaction',
        t('matrix.col.transaction'),
        (e) => (e.transactionType === '*' ? t('matrix.any') : e.transactionType),
        { size: 190 },
      ),
      textColumn<MatrixEntry>(
        'channel',
        t('matrix.col.channel'),
        (e) => dim('channel', e.channel),
        {
          size: 140,
        },
      ),
      textColumn<MatrixEntry>('actor', t('matrix.col.actor'), (e) => dim('actor', e.actorType), {
        size: 130,
      }),
      textColumn<MatrixEntry>(
        'product',
        t('matrix.col.product'),
        (e) => (e.productLine === '*' ? t('matrix.any') : e.productLine),
        { size: 120 },
      ),
      statusColumn<MatrixEntry>(
        'outcome',
        t('matrix.col.outcome'),
        (e) => e.outcome,
        (e) => <OutcomePill outcome={e.outcome} />,
        { size: 130 },
      ),
      textColumn<MatrixEntry>(
        'max',
        t('matrix.col.max'),
        (e) => (e.maxAmount ? fmt.money({ amount: e.maxAmount, currency: 'EUR' }) : '—'),
        { size: 120 },
      ),
      statusColumn<MatrixEntry>(
        'level',
        t('matrix.col.level'),
        (e) => e.level,
        (e) => <LevelPill level={e.level} />,
        { size: 130 },
      ),
      ...(editable
        ? [
            actionsColumn<MatrixEntry>(
              t('matrix.col.actions'),
              (e) =>
                isFinal(e.level) ? (
                  <span className={matrixStyles.hint}>{t('matrix.entry.final')}</span>
                ) : (
                  <span className={styles.actions}>
                    <Button
                      variant="secondary"
                      size="sm"
                      onPress={() => {
                        onEdit(e);
                      }}
                    >
                      {t('matrix.entry.edit')}
                    </Button>
                    <Button
                      variant="ghost"
                      size="sm"
                      onPress={() => {
                        onRemove(e);
                      }}
                    >
                      {t('matrix.entry.remove')}
                    </Button>
                  </span>
                ),
              { size: 200 },
            ),
          ]
        : []),
    ],
    [t, fmt, dim, editable, onEdit, onRemove],
  );
  return (
    <SimpleTable<MatrixEntry>
      aria-label={t('matrix.entries.title')}
      columns={columns}
      data={rows}
      getRowId={entryKey}
      getRowLabel={(e) => entryKey(e)}
    />
  );
}

function ResultsTable({ results, label }: { results: ScenarioResult[]; label: string }) {
  const { t } = useTranslation('channels');
  const columns = useMemo<DataColumn<ScenarioResult>[]>(
    () => [
      textColumn<ScenarioResult>('name', t('matrix.results.name'), (r) => r.name, { size: 220 }),
      statusColumn<ScenarioResult>(
        'expected',
        t('matrix.results.expected'),
        (r) => r.expected,
        (r) => <OutcomePill outcome={r.expected} />,
        { size: 130 },
      ),
      statusColumn<ScenarioResult>(
        'actual',
        t('matrix.results.actual'),
        (r) => r.actual,
        (r) => <OutcomePill outcome={r.actual} />,
        { size: 130 },
      ),
      textColumn<ScenarioResult>(
        'pass',
        t('matrix.results.verdict'),
        (r) => t(r.pass ? 'matrix.results.pass' : 'matrix.results.fail'),
        { size: 110 },
      ),
      textColumn<ScenarioResult>('entry', t('matrix.results.entry'), (r) => r.entryKey ?? '—', {
        size: 320,
      }),
      textColumn<ScenarioResult>(
        'reasons',
        t('matrix.results.reasons'),
        (r) => r.reasons.join(', '),
        {
          size: 200,
        },
      ),
    ],
    [t],
  );
  return (
    <SimpleTable<ScenarioResult>
      aria-label={label}
      columns={columns}
      data={results}
      getRowId={(r) => r.name}
      getRowLabel={(r) => r.name}
    />
  );
}

interface DiffRow {
  id: string;
  kind: 'added' | 'removed' | 'changed';
  entry: MatrixEntry;
  before?: MatrixEntry;
}

function DiffTable({ diff }: { diff: MatrixDiff }) {
  const { t } = useTranslation('channels');
  const fmt = useFormat();
  const rows = useMemo<DiffRow[]>(
    () => [
      ...diff.added.map((entry) => ({ id: `a:${entryKey(entry)}`, kind: 'added' as const, entry })),
      ...diff.removed.map((entry) => ({
        id: `r:${entryKey(entry)}`,
        kind: 'removed' as const,
        entry,
      })),
      ...diff.changed.map((c) => ({
        id: `c:${c.key}`,
        kind: 'changed' as const,
        entry: c.after,
        before: c.before,
      })),
    ],
    [diff],
  );
  const describe = (e: MatrixEntry) =>
    `${t(`matrix.outcome.${e.outcome}`)}${e.maxAmount ? ` ≤ ${fmt.money({ amount: e.maxAmount, currency: 'EUR' })}` : ''}`;
  const columns = useMemo<DataColumn<DiffRow>[]>(
    () => [
      textColumn<DiffRow>('kind', t('matrix.diff.kind'), (r) => t(`matrix.diff.${r.kind}`), {
        size: 110,
      }),
      textColumn<DiffRow>('entry', t('matrix.diff.entry'), (r) => entryKey(r.entry), { size: 360 }),
      textColumn<DiffRow>(
        'change',
        t('matrix.diff.change'),
        (r) =>
          r.kind === 'changed' && r.before
            ? `${describe(r.before)} → ${describe(r.entry)}`
            : describe(r.entry),
        { size: 320 },
      ),
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps -- `describe` only depends on t and fmt
    [t, fmt],
  );
  return (
    <SimpleTable<DiffRow>
      aria-label={t('matrix.diff.title')}
      columns={columns}
      data={rows}
      getRowId={(r) => r.id}
      getRowLabel={(r) => entryKey(r.entry)}
    />
  );
}

type Dialog =
  | { kind: 'entry'; entry?: MatrixEntry }
  | { kind: 'remove'; entry: MatrixEntry }
  | { kind: 'scenario' }
  | { kind: 'submit' }
  | { kind: 'schedule' };

function MatrixView({ detail, isActive }: { detail: MatrixDetail; isActive: boolean }) {
  const { t } = useTranslation('channels');
  const { maker, checker } = useRoleFlags();
  const matrix = detail.version.matrix;
  const diff = useMatrixDiff(matrix.matrixId);
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [scenarios, setScenarios] = useState<ScenarioInput[]>([]);
  const run = useRunScenarios();
  const save = useUpdateEntry();
  const { keyFor, release } = useIdempotencyKey();
  const draft = matrix.status === 'DRAFT';
  const submitted = matrix.status === 'SUBMITTED';
  const prepared = iPrepared(matrix);
  const changes = changeCount(diff.data?.diff);
  const failing = detail.results.filter((r) => !r.pass);
  const close = () => {
    setDialog(null);
  };
  return (
    <>
      <Section
        title={t('matrix.version.title')}
        family={draft ? 'info' : submitted ? 'warning' : 'success'}
        meta={<StatusBadge status={matrix.status} />}
        actions={
          <>
            {draft && maker ? (
              <Button
                variant="primary"
                isDisabled={failing.length > 0}
                onPress={() => {
                  setDialog({ kind: 'submit' });
                }}
              >
                {t('matrix.submit.open')}
              </Button>
            ) : null}
            {submitted && checker ? (
              <Button
                variant="primary"
                isDisabled={prepared}
                onPress={() => {
                  setDialog({ kind: 'schedule' });
                }}
              >
                {t('matrix.schedule.open')}
              </Button>
            ) : null}
          </>
        }
      >
        <div className={styles.stack}>
          <Facts detail={detail} />
          <Flow status={matrix.status} />
          {draft && maker ? (
            <Banner variant="info" live="none" title={t('matrix.banner.draftTitle')}>
              {t('matrix.banner.draft')}
            </Banner>
          ) : null}
          {draft && !maker ? (
            <Banner variant="info" live="none" title={t('matrix.banner.readOnly')} />
          ) : null}
          {draft && failing.length > 0 ? (
            <Banner
              variant="warning"
              live="none"
              title={t('matrix.banner.failing', { count: failing.length })}
            >
              {t('matrix.banner.failingBody')}
            </Banner>
          ) : null}
          {submitted && prepared ? (
            <Banner variant="warning" live="none" title={t('matrix.banner.sodTitle')}>
              {t('matrix.banner.sod')}
            </Banner>
          ) : null}
          {submitted && !prepared && checker ? (
            <Banner variant="info" live="none" title={t('matrix.banner.checkTitle')}>
              {t('matrix.banner.check')}
            </Banner>
          ) : null}
          {submitted && !prepared && !checker ? (
            <Banner variant="info" live="none" title={t('matrix.banner.waiting')} />
          ) : null}
          {matrix.status === 'SCHEDULED' ? (
            <Banner variant="success" live="none" title={t('matrix.banner.scheduled')}>
              {isActive ? t('matrix.banner.inForce') : t('matrix.banner.scheduledBody')}
            </Banner>
          ) : null}
        </div>
      </Section>

      <Section
        title={t('matrix.entries.title')}
        count={detail.version.entries.length}
        actions={
          draft && maker ? (
            <Button
              variant="secondary"
              onPress={() => {
                setDialog({ kind: 'entry' });
              }}
            >
              {t('matrix.entry.add')}
            </Button>
          ) : null
        }
      >
        <div className={styles.stack}>
          <p className={matrixStyles.hint}>{t('matrix.entries.lead')}</p>
          <EntryGrid
            detail={detail}
            editable={draft && maker}
            onEdit={(entry) => {
              setDialog({ kind: 'entry', entry });
            }}
            onRemove={(entry) => {
              setDialog({ kind: 'remove', entry });
            }}
          />
        </div>
      </Section>

      <Section
        title={t('matrix.scenarios.title')}
        family={failing.length > 0 ? 'danger' : 'success'}
        count={detail.results.length}
        actions={
          <Button
            variant="secondary"
            onPress={() => {
              setDialog({ kind: 'scenario' });
            }}
          >
            {t('matrix.scenario.add')}
          </Button>
        }
      >
        <div className={styles.stack}>
          <p className={matrixStyles.hint}>{t('matrix.scenarios.lead')}</p>
          {detail.results.length === 0 ? (
            <EmptyState
              kind="first-use"
              headingLevel={3}
              headline={t('matrix.scenarios.emptyTitle')}
              description={t('matrix.scenarios.emptyBody')}
            />
          ) : (
            <ResultsTable results={detail.results} label={t('matrix.scenarios.stored')} />
          )}

          {scenarios.length > 0 ? (
            <div className={styles.stack}>
              <h3 className={styles.subTitle}>
                {t('matrix.scenarios.pending', { count: scenarios.length })}
              </h3>
              <ul
                className={matrixStyles.scenarioList}
                aria-label={t('matrix.scenarios.pendingList')}
              >
                {scenarios.map((s, index) => (
                  <li key={`${s.name}:${String(index)}`} className={matrixStyles.scenarioRow}>
                    <span className={matrixStyles.scenarioText}>
                      <strong>{s.name}</strong>
                      <span className={matrixStyles.hint}>
                        {' '}
                        {s.transactionType} · {s.channel} · {s.actorType}
                        {s.amount ? ` · ${s.amount}` : ''}
                      </span>
                    </span>
                    <OutcomePill outcome={s.expect} />
                    <Button
                      variant="ghost"
                      size="sm"
                      onPress={() => {
                        setScenarios((all) => all.filter((_, i) => i !== index));
                      }}
                    >
                      {t('matrix.scenario.drop')}
                    </Button>
                  </li>
                ))}
              </ul>
              {run.isError ? (
                <ProblemBanner error={run.error} title={t('matrix.scenarios.runFailed')} />
              ) : null}
              {save.isError ? (
                <ProblemBanner error={save.error} title={t('matrix.scenarios.saveFailed')} />
              ) : null}
              <div className={styles.actions}>
                <Button
                  variant="primary"
                  isLoading={run.isPending}
                  onPress={() => {
                    const body = { matrixId: matrix.matrixId, scenarios };
                    run.mutate({ body, key: keyFor({ run: body }) }, { onSuccess: release });
                  }}
                >
                  {t('matrix.scenarios.run')}
                </Button>
                {draft && maker ? (
                  <Button
                    variant="secondary"
                    isLoading={save.isPending}
                    onPress={() => {
                      const body = { matrixId: matrix.matrixId, scenarios };
                      save.mutate(
                        { body, key: keyFor({ save: body }) },
                        {
                          onSuccess: () => {
                            release();
                            setScenarios([]);
                            run.reset();
                          },
                        },
                      );
                    }}
                  >
                    {t('matrix.scenarios.save')}
                  </Button>
                ) : null}
              </div>
              {draft && maker ? (
                <p className={matrixStyles.hint}>{t('matrix.scenarios.saveNote')}</p>
              ) : null}
            </div>
          ) : null}

          {run.data ? (
            <div className={styles.stack}>
              <h3 className={styles.subTitle}>{t('matrix.scenarios.runResults')}</h3>
              <ResultsTable results={run.data.results} label={t('matrix.scenarios.runResults')} />
            </div>
          ) : null}
        </div>
      </Section>

      <Section title={t('matrix.diff.title')} count={diff.data ? changes : undefined}>
        <QueryView query={diff}>
          {(answer) =>
            changeCount(answer.diff) === 0 || !answer.diff ? (
              <p className={matrixStyles.hint}>{t('matrix.diff.none')}</p>
            ) : (
              <div className={styles.stack}>
                <p className={matrixStyles.hint}>{t('matrix.diff.lead')}</p>
                <DiffTable diff={answer.diff} />
              </div>
            )
          }
        </QueryView>
      </Section>

      {dialog?.kind === 'entry' ? (
        <EntryDialog
          matrixId={matrix.matrixId}
          {...(dialog.entry ? { entry: dialog.entry } : {})}
          onClose={close}
        />
      ) : null}
      {dialog?.kind === 'remove' ? (
        <RemoveDialog matrixId={matrix.matrixId} entry={dialog.entry} onClose={close} />
      ) : null}
      {dialog?.kind === 'scenario' ? (
        <ScenarioDialog
          onClose={close}
          onAdd={(s) => {
            setScenarios((all) => [...all, s]);
          }}
        />
      ) : null}
      {dialog?.kind === 'submit' ? (
        <SubmitDialog matrixId={matrix.matrixId} changes={changes} onClose={close} />
      ) : null}
      {dialog?.kind === 'schedule' ? (
        <ScheduleDialog matrixId={matrix.matrixId} changes={changes} onClose={close} />
      ) : null}
    </>
  );
}

function OpenVersion({ current, onOpen }: { current: string; onOpen: (id: string) => void }) {
  const { t } = useTranslation('channels');
  const [text, setText] = useState('');
  const trimmed = text.trim();
  const invalid = trimmed !== '' && !idPattern.test(trimmed);
  const recent = readRecent(recentKind).filter((id) => id !== current);
  return (
    <div className={styles.stack}>
      <div className={matrixStyles.openRow}>
        <TextField
          label={t('matrix.open.label')}
          helperText={t('matrix.open.help')}
          value={text}
          onChange={setText}
          errorMessage={invalid ? t('matrix.open.invalid') : undefined}
        />
        <Button
          variant="secondary"
          isDisabled={trimmed === '' || invalid}
          onPress={() => {
            onOpen(trimmed.toLowerCase());
            setText('');
          }}
        >
          {t('matrix.open.submit')}
        </Button>
        {current !== 'active' ? (
          <Button
            variant="ghost"
            onPress={() => {
              onOpen('active');
            }}
          >
            {t('matrix.open.inForce')}
          </Button>
        ) : null}
      </div>
      {recent.length > 0 ? (
        <ul className={matrixStyles.recent} aria-label={t('matrix.open.recent')}>
          {recent.map((id) => (
            <li key={id}>
              <Button
                variant="ghost"
                size="sm"
                onPress={() => {
                  onOpen(id);
                }}
              >
                {shortId(id)}
              </Button>
            </li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}

/** BO-CHN-16 (REQ-CHN-047..052, 056..058): edit a draft of the transaction-permission matrix, test it, and take it through maker and checker. */
export function PermissionMatrixPage() {
  const { t } = useTranslation('channels');
  const { maker } = useRoleFlags();
  const [params, setParams] = useSearchParams();
  const selected = params.get('matrix') ?? 'active';
  const query = useMatrix(selected);
  const create = useCreateDraft();
  const { keyFor, release } = useIdempotencyKey();
  const open = (id: string) => {
    setParams(id === 'active' ? {} : { matrix: id }, { replace: true });
  };
  const loadedId = query.data?.version.matrix.matrixId;
  useEffect(() => {
    if (loadedId && selected !== 'active') rememberRecent(recentKind, loadedId);
  }, [loadedId, selected]);
  const startDraft = () => {
    const body = {};
    create.mutate(
      { body, key: keyFor(body) },
      {
        onSuccess: (result) => {
          release();
          rememberRecent(recentKind, result.version.matrix.matrixId);
          open(result.version.matrix.matrixId);
        },
      },
    );
  };
  // None in force yet: the server answers 404 for `active`; a draft then starts from the built-in baseline.
  const noneInForce =
    selected === 'active' && query.isError && problemOf(query.error).status === 404;
  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        title={t('matrix.title')}
        overline={t('overline')}
        description={t('matrix.lead')}
        actions={
          maker ? (
            <Button variant="primary" isLoading={create.isPending} onPress={startDraft}>
              {t('matrix.createDraft')}
            </Button>
          ) : null
        }
      />
      {create.isError ? (
        <ProblemBanner error={create.error} title={t('matrix.createFailed')} />
      ) : null}
      <Section title={t('matrix.open.title')} family="brand">
        <OpenVersion current={selected} onOpen={open} />
      </Section>
      {noneInForce ? (
        <Section title={t('matrix.version.title')} family="warning">
          <EmptyState
            kind="first-use"
            headingLevel={3}
            headline={t('matrix.none.title')}
            description={t('matrix.none.body')}
          />
        </Section>
      ) : (
        <QueryView query={query} notFoundMessage={t('matrix.notFound')}>
          {(detail) => (
            <MatrixView
              key={detail.version.matrix.matrixId}
              detail={detail}
              isActive={selected === 'active'}
            />
          )}
        </QueryView>
      )}
    </div>
  );
}
