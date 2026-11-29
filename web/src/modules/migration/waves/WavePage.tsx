import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  EmptyState,
  Select,
  StatusPill,
  TextField,
  announce,
  dateColumn,
  identifierColumn,
  statusColumn,
  textColumn,
  toast,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import staff from '../../staff/staff.module.css';
import { useMigrationCaller } from '../access';
import { CommandDialog } from '../CommandDialog';
import styles from '../Migration.module.css';
import { MigrationSubnav } from '../MigrationSubnav';
import { useSpecs } from '../quality/api';
import {
  rememberWave,
  termStates,
  useWave,
  useWaveCommand,
  type Wave,
  type WaveCommand,
  type WaveTerm,
} from './api';

const all = 'ALL';
type Semantic = 'disabled' | 'pending-approval' | 'info' | 'success' | 'warning' | 'error';

const termSemantic: Record<string, Semantic> = {
  PLANNED: 'info',
  OFFERED: 'pending-approval',
  CONVERTED: 'success',
  EXCLUDED: 'disabled',
  WITHDRAWN: 'warning',
  NOT_CONVERTED: 'warning',
};

export function TermStatePill({ state }: { state: string }) {
  const { t } = useTranslation('migration');
  return (
    <StatusPill
      semantic={termSemantic[state] ?? 'disabled'}
      text={t(`waves.state.${state}`, { defaultValue: state })}
      announceChanges={false}
    />
  );
}

type Dialogs = { kind: 'convert' } | { kind: 'close' } | { kind: 'adjust'; term: WaveTerm } | null;

/** Wave detail: the count equation, term states, conversion batches, sign-off blockers and the wave commands. */
export function WavePage() {
  const { t } = useTranslation('migration');
  const { waveId = '' } = useParams();
  const { canWork } = useMigrationCaller();
  const [filter, setFilter] = useState<string>(all);
  const query = useWave(waveId, filter === all ? '' : filter);
  const waveName = query.data?.name;

  useEffect(() => {
    if (waveName) rememberWave({ waveId, name: waveName });
  }, [waveId, waveName]);

  return (
    <div className={staff.page}>
      <QueryView query={query} notFoundMessage={t('waves.notFound')}>
        {(wave) => <WaveBody wave={wave} canWork={canWork} filter={filter} setFilter={setFilter} />}
      </QueryView>
      {query.isPending || query.isError ? <MigrationSubnav current="waves" /> : null}
    </div>
  );
}

function WaveBody(props: {
  wave: Wave;
  canWork: boolean;
  filter: string;
  setFilter: (value: string) => void;
}) {
  const { wave, canWork, filter, setFilter } = props;
  const { t } = useTranslation('migration');
  const { keyFor, release } = useIdempotencyKey();
  const run = useWaveCommand(wave.waveId);
  const [dialog, setDialog] = useState<Dialogs>(null);
  const [specId, setSpecId] = useState<string | null>(null);
  const [batchName, setBatchName] = useState('');
  const [reason, setReason] = useState('');
  const [adjustAction, setAdjustAction] = useState<string>('EXCLUDE');
  const [tried, setTried] = useState(false);
  const specs = useSpecs();
  const closed = wave.status !== 'PLANNED';

  const approved = (specs.data?.items ?? []).filter(
    (s) => s.status === 'APPROVED' && s.sourceObjectType === wave.objectType,
  );

  const send = (command: WaveCommand, done: string) => {
    run.mutate(
      { command, key: keyFor(command) },
      {
        onSuccess: () => {
          release();
          setDialog(null);
          setReason('');
          setTried(false);
          announce(t(done));
          toast.success({ title: t(done), description: wave.name });
        },
      },
    );
  };
  const open = (next: Dialogs) => {
    run.reset();
    setTried(false);
    setReason('');
    setDialog(next);
  };

  const columns = useMemo<DataColumn<WaveTerm>[]>(
    () => [
      identifierColumn<WaveTerm>('key', t('waves.columns.key'), (r) => r.legacyKey, { size: 150 }),
      dateColumn<WaveTerm>('end', t('waves.columns.termEnd'), (r) => r.termEnd, { size: 130 }),
      statusColumn<WaveTerm>(
        'state',
        t('waves.columns.state'),
        (r) => r.state,
        (r) => <TermStatePill state={r.state} />,
        { size: 150 },
      ),
      identifierColumn<WaveTerm>('batch', t('waves.columns.batch'), (r) => r.batchId ?? '—', {
        size: 280,
      }),
      textColumn<WaveTerm>('reason', t('waves.columns.reason'), (r) => r.reason ?? '—', {
        size: 320,
      }),
      statusColumn<WaveTerm>(
        'actions',
        t('waves.columns.actions'),
        () => '',
        (r) =>
          canWork && !closed && (r.state === 'PLANNED' || r.state === 'OFFERED') ? (
            <Button
              variant="ghost"
              aria-label={t('waves.adjustFor', { key: r.legacyKey })}
              onPress={() => {
                setAdjustAction(r.state === 'PLANNED' ? 'EXCLUDE' : 'WITHDRAW');
                open({ kind: 'adjust', term: r });
              }}
            >
              {t('waves.adjust')}
            </Button>
          ) : null,
        { size: 130 },
      ),
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [t, canWork, closed],
  );

  const equationTerms = termStates.map((s) => wave.counts[s] ?? 0);
  const sum = equationTerms.reduce((a, b) => a + b, 0);
  const blockers = wave.signoff?.blockers ?? [];

  return (
    <>
      <PageHeader
        overline={t('overline')}
        title={wave.name}
        recordId={wave.waveId}
        subtitle={
          <StatusPill
            semantic={closed ? 'success' : 'info'}
            text={t(`waves.status.${wave.status}`, { defaultValue: wave.status })}
          />
        }
        actions={
          <LinkButton variant="secondary" to="/admin/migration/waves">
            {t('waves.back')}
          </LinkButton>
        }
        facts={[
          { id: 'src', label: t('waves.source'), value: `${wave.source} · ${wave.snapshot}` },
          {
            id: 'window',
            label: t('waves.window'),
            value: t('waves.windowValue', { from: wave.windowFrom, to: wave.windowTo }),
          },
          { id: 'type', label: t('waves.objectType'), value: wave.objectType },
          { id: 'by', label: t('waves.createdBy'), value: wave.createdBy },
        ]}
      />
      <MigrationSubnav current="waves" />
      <Section
        title={t('waves.equationTitle')}
        meta={
          <StatusPill
            semantic={wave.equationHolds ? 'success' : 'error'}
            text={t(wave.equationHolds ? 'waves.equationHolds' : 'waves.equationBroken')}
          />
        }
      >
        <ul className={styles.equation} aria-label={t('waves.equationTitle')}>
          {termStates.map((s, i) => (
            <li key={s}>
              {i > 0 ? (
                <span className={styles.op} aria-hidden="true">
                  +
                </span>
              ) : null}
              <TermStatePill state={s} /> <strong>{wave.counts[s] ?? 0}</strong>
            </li>
          ))}
          <li>
            <span className={styles.op} aria-hidden="true">
              =
            </span>
            <strong>{sum}</strong>
          </li>
        </ul>
        <p className="ds-caption">{t('waves.equationHelp', { selected: wave.selectedCount })}</p>
        {wave.held ? (
          <Banner variant="warning" live="none" title={t('waves.heldTitle')}>
            {t('waves.held', { count: wave.held })}
          </Banner>
        ) : null}
      </Section>
      <Section title={t('waves.commandsTitle')}>
        {canWork ? (
          <div className={styles.stack}>
            <div className={styles.actions}>
              <Button
                variant="secondary"
                isDisabled={closed}
                onPress={() => {
                  setSpecId(null);
                  setBatchName('');
                  open({ kind: 'convert' });
                }}
              >
                {t('waves.convert')}
              </Button>
              <Button
                variant="commit"
                isDisabled={closed}
                onPress={() => {
                  open({ kind: 'close' });
                }}
              >
                {t('waves.close')}
              </Button>
            </div>
            <p className="ds-caption">{t(closed ? 'waves.closedHelp' : 'waves.commandsHelp')}</p>
          </div>
        ) : (
          <Banner variant="info" live="none" title={t('waves.readOnly')}>
            {t('waves.readOnlyHelp')}
          </Banner>
        )}
        {!closed && blockers.length > 0 ? (
          <Banner variant="warning" live="none" title={t('waves.blockedTitle')}>
            <ul className={styles.stack}>
              {blockers.map((b) => (
                <li key={b}>
                  {t(`waves.blocker.${b.split(':')[0] ?? b}`, {
                    defaultValue: b,
                    role: b.split(':')[1] ?? '',
                  })}
                </li>
              ))}
            </ul>
          </Banner>
        ) : null}
      </Section>
      <Section title={t('waves.batchesTitle')} count={wave.batches.length}>
        {wave.batches.length > 0 ? (
          <ul className={styles.timeline} aria-label={t('waves.batchesTitle')}>
            {wave.batches.map((b) => (
              <li key={b.batchId}>
                <LinkButton to={`/admin/migration/batches/${b.batchId}`}>
                  {t('waves.batchLink', { count: b.itemCount })}
                </LinkButton>
                <span className="ds-mono ds-caption">{b.batchId}</span>
                <span className="ds-caption">{b.status}</span>
              </li>
            ))}
          </ul>
        ) : (
          <p className="ds-caption">{t('waves.noBatches')}</p>
        )}
      </Section>
      <Section title={t('waves.termsTitle')} count={wave.terms.length}>
        <div className={styles.inline}>
          <Select
            label={t('waves.filter')}
            options={[
              { id: all, label: t('waves.allStates') },
              ...termStates.map((s) => ({ id: s, label: t(`waves.state.${s}`) })),
            ]}
            value={filter}
            onChange={(value) => {
              setFilter(value ?? all);
            }}
          />
        </div>
        <div className={styles.scroll}>
          <SimpleTable<WaveTerm>
            aria-label={t('waves.termsTitle')}
            columns={columns}
            data={wave.terms}
            getRowId={(r) => r.legacyKey}
            getRowLabel={(r) => r.legacyKey}
            emptyState={
              <EmptyState
                kind="filtered"
                headingLevel={3}
                filters={[{ label: t('waves.filter'), value: t(`waves.state.${filter}`) }]}
                onClearFilters={() => {
                  setFilter(all);
                }}
              />
            }
          />
        </div>
      </Section>

      {dialog?.kind === 'convert' ? (
        <CommandDialog
          title={t('waves.convertTitle')}
          lead={t('waves.convertLead')}
          submitLabel={t('waves.convertSubmit')}
          isBusy={run.isPending}
          error={run.error}
          onClose={() => {
            setDialog(null);
          }}
          onSubmit={() => {
            setTried(true);
            if (!specId) return;
            send(
              {
                action: 'convert',
                body: {
                  waveId: wave.waveId,
                  specId,
                  ...(batchName.trim() ? { batchName: batchName.trim() } : {}),
                },
              },
              'waves.done.convert',
            );
          }}
        >
          <Select
            label={t('waves.spec')}
            options={approved.map((s) => ({
              id: s.specId,
              label: `${s.name} v${String(s.version)}`,
              description: `${s.sourceObjectType} → ${s.targetModule}.${s.targetObjectType}`,
            }))}
            value={specId}
            onChange={setSpecId}
            {...(approved.length === 0 ? { helperText: t('waves.noApprovedSpec') } : {})}
            errorMessage={tried && !specId ? t('waves.specRequired') : undefined}
          />
          <TextField
            label={t('waves.batchName')}
            value={batchName}
            onChange={setBatchName}
            helperText={t('waves.batchNameHelp')}
          />
        </CommandDialog>
      ) : null}

      {dialog?.kind === 'close' ? (
        <CommandDialog
          title={t('waves.closeTitle')}
          lead={t('waves.closeLead')}
          submitLabel={t('waves.closeSubmit')}
          tone="warning"
          isBusy={run.isPending}
          error={run.error}
          onClose={() => {
            setDialog(null);
          }}
          onSubmit={() => {
            send({ action: 'close', body: { waveId: wave.waveId } }, 'waves.done.close');
          }}
        />
      ) : null}

      {dialog?.kind === 'adjust' ? (
        <CommandDialog
          title={t('waves.adjustTitle', { key: dialog.term.legacyKey })}
          lead={t('waves.adjustLead')}
          submitLabel={t('waves.adjustSubmit')}
          isBusy={run.isPending}
          error={run.error}
          onClose={() => {
            setDialog(null);
          }}
          onSubmit={() => {
            setTried(true);
            if (!reason.trim()) return;
            send(
              {
                action: 'adjust',
                body: {
                  waveId: wave.waveId,
                  legacyKey: dialog.term.legacyKey,
                  action: adjustAction === 'WITHDRAW' ? 'WITHDRAW' : 'EXCLUDE',
                  reason: reason.trim(),
                },
              },
              'waves.done.adjust',
            );
          }}
        >
          <Select
            label={t('waves.adjustAction')}
            options={[
              {
                id: 'EXCLUDE',
                label: t('waves.actionExclude'),
                isDisabled: dialog.term.state !== 'PLANNED',
              },
              { id: 'WITHDRAW', label: t('waves.actionWithdraw') },
            ]}
            value={adjustAction}
            onChange={(v) => {
              setAdjustAction(v ?? 'EXCLUDE');
            }}
          />
          <TextField
            label={t('waves.reason')}
            multiline
            minRows={2}
            value={reason}
            onChange={setReason}
            errorMessage={tried && !reason.trim() ? t('waves.reasonRequired') : undefined}
          />
        </CommandDialog>
      ) : null}
    </>
  );
}
