import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  Checkbox,
  cx,
  EmptyState,
  KpiTile,
  Select,
  StatusPill,
  TextField,
  announce,
  identifierColumn,
  statusColumn,
  textColumn,
  toast,
  type DataColumn,
} from '../../../design-system';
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
  usePreview,
  usePublishSpec,
  useSnapshots,
  useSpecs,
  type MappingFieldSpec,
  type MappingPreviewItem,
  type MappingSpec,
  type SpecStatus,
} from './api';

type Semantic = 'disabled' | 'pending-approval' | 'info' | 'success' | 'warning' | 'error';
const specSemantic: Record<SpecStatus, Semantic> = {
  DRAFT: 'disabled',
  PENDING_APPROVAL: 'pending-approval',
  APPROVED: 'success',
  REJECTED: 'error',
};

function SpecStatusPill({ status }: { status: SpecStatus }) {
  const { t } = useTranslation('migration');
  return <StatusPill semantic={specSemantic[status]} text={t(`mapping.status.${status}`)} />;
}

type Decision = 'request' | 'approve' | 'reject';

/** Mapping specs: versions with status, the field mappings and code tables, maker-checker publish and the preview. */
export function MappingPage() {
  const { t } = useTranslation('migration');
  const { canWork } = useMigrationCaller();
  const { keyFor, release } = useIdempotencyKey();
  const specs = useSpecs();
  const snapshots = useSnapshots();
  const publish = usePublishSpec();
  const preview = usePreview();
  const [specId, setSpecId] = useState<string | null>(null);
  const [snapshotId, setSnapshotId] = useState<string | null>(null);
  const [sample, setSample] = useState('25');
  const [requireClean, setRequireClean] = useState(false);
  const [decision, setDecision] = useState<Decision | null>(null);
  const [comment, setComment] = useState('');

  const list = specs.data?.items;
  const chosen = list?.find((s) => s.specId === specId) ?? list?.[0];
  const snaps = snapshots.data?.items ?? [];
  const snap = snapshotId ?? snaps.find((s) => s.status === 'ACTIVE')?.snapshotId ?? null;

  const fieldColumns = useMemo<DataColumn<MappingFieldSpec>[]>(
    () => [
      identifierColumn<MappingFieldSpec>('target', t('mapping.columns.target'), (f) => f.target, {
        size: 160,
      }),
      identifierColumn<MappingFieldSpec>(
        'source',
        t('mapping.columns.source'),
        (f) => f.source ?? '—',
        { size: 150 },
      ),
      textColumn<MappingFieldSpec>(
        'transform',
        t('mapping.columns.transform'),
        (f) => f.transform,
        {
          size: 120,
        },
      ),
      textColumn<MappingFieldSpec>(
        'detail',
        t('mapping.columns.detail'),
        (f) =>
          f.codeMap ?? f.value ?? f.format ?? (f.scale === null ? null : String(f.scale)) ?? '—',
        { size: 150 },
      ),
      textColumn<MappingFieldSpec>(
        'required',
        t('mapping.columns.required'),
        (f) => (f.required ? t('mapping.yes') : t('mapping.no')),
        { size: 100 },
      ),
    ],
    [t],
  );

  const send = (spec: MappingSpec, kind: Decision) => {
    const body = {
      specId: spec.specId,
      ...(kind === 'reject' ? { reject: true } : {}),
      ...(comment.trim() ? { comment: comment.trim() } : {}),
    };
    publish.mutate(
      { body, key: keyFor(body) },
      {
        onSuccess: () => {
          release();
          setDecision(null);
          setComment('');
          announce(t(`mapping.done.${kind}`));
          toast.success({ title: t(`mapping.done.${kind}`), description: spec.name });
        },
      },
    );
  };

  const runPreview = (spec: MappingSpec) => {
    if (!snap) return;
    const n = Math.min(500, Math.max(1, Number.parseInt(sample, 10) || 25));
    preview.mutate({
      specId: spec.specId,
      snapshotId: snap,
      sampleSize: n,
      requireCleanDq: requireClean,
    });
  };

  const itemColumns = useMemo<DataColumn<MappingPreviewItem>[]>(
    () => [
      identifierColumn<MappingPreviewItem>('key', t('mapping.preview.key'), (i) => i.legacyKey, {
        size: 140,
      }),
      statusColumn<MappingPreviewItem>(
        'result',
        t('mapping.preview.result'),
        (i) => String(i.issues.length),
        (i) => (
          <StatusPill
            semantic={i.issues.length === 0 ? 'success' : 'warning'}
            text={
              i.issues.length === 0
                ? t('mapping.preview.clean')
                : t('mapping.preview.issues', { count: i.issues.length })
            }
            announceChanges={false}
          />
        ),
        { size: 140 },
      ),
      textColumn<MappingPreviewItem>(
        'issueText',
        t('mapping.preview.issueText'),
        (i) => i.issues.map((x) => `${x.code} ${x.field}`).join(', ') || '—',
        { size: 300 },
      ),
      textColumn<MappingPreviewItem>(
        'payload',
        t('mapping.preview.payload'),
        (i) => JSON.stringify(i.payload),
        { size: 460 },
      ),
    ],
    [t],
  );

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('mapping.title')}
        description={t('mapping.lead')}
      />
      <MigrationSubnav current="mapping" />
      <QueryView query={specs}>
        {({ items }) =>
          items.length === 0 || !chosen ? (
            <EmptyState kind="first-use" headline={t('mapping.noSpecs')} />
          ) : (
            <>
              <Section title={t('mapping.versionsTitle')} count={items.length}>
                <div className={styles.scroll}>
                  <SimpleTable<MappingSpec>
                    aria-label={t('mapping.versionsTitle')}
                    data={items}
                    getRowId={(s) => s.specId}
                    getRowLabel={(s) => `${s.name} v${String(s.version)}`}
                    onOpen={(s) => {
                      setSpecId(s.specId);
                      preview.reset();
                    }}
                    columns={[
                      textColumn<MappingSpec>('name', t('mapping.columns.name'), (s) => s.name, {
                        size: 200,
                      }),
                      textColumn<MappingSpec>(
                        'version',
                        t('mapping.columns.version'),
                        (s) => `v${String(s.version)}`,
                        { size: 110 },
                      ),
                      statusColumn<MappingSpec>(
                        'status',
                        t('mapping.columns.status'),
                        (s) => s.status,
                        (s) => <SpecStatusPill status={s.status} />,
                        { size: 190 },
                      ),
                      textColumn<MappingSpec>(
                        'target',
                        t('mapping.columns.mapsTo'),
                        (s) => `${s.sourceObjectType} → ${s.targetModule}.${s.targetObjectType}`,
                        { size: 260 },
                      ),
                      textColumn<MappingSpec>(
                        'maker',
                        t('mapping.columns.maker'),
                        (s) => s.createdBy,
                        { size: 200 },
                      ),
                    ]}
                  />
                </div>
              </Section>

              <Section
                title={t('mapping.detailTitle', { name: chosen.name, version: chosen.version })}
                meta={<SpecStatusPill status={chosen.status} />}
              >
                {chosen.description ? <p>{chosen.description}</p> : null}
                <p className="ds-caption">
                  {t('mapping.hash')}{' '}
                  <span className={cx('ds-mono', styles.hash)}>
                    {chosen.contentHash.slice(0, 24)}
                  </span>
                </p>
                {chosen.status === 'PENDING_APPROVAL' ? (
                  <Banner variant="info" live="none" title={t('mapping.pendingTitle')}>
                    {t('mapping.pendingHelp', { who: chosen.requestedBy ?? chosen.createdBy })}
                  </Banner>
                ) : null}
                {chosen.status === 'REJECTED' && chosen.decisionComment ? (
                  <Banner variant="warning" live="none" title={t('mapping.rejectedTitle')}>
                    {chosen.decisionComment}
                  </Banner>
                ) : null}
                {canWork && (chosen.status === 'DRAFT' || chosen.status === 'PENDING_APPROVAL') ? (
                  <div className={styles.actions}>
                    {chosen.status === 'DRAFT' ? (
                      <Button
                        variant="primary"
                        onPress={() => {
                          publish.reset();
                          setDecision('request');
                        }}
                      >
                        {t('mapping.request')}
                      </Button>
                    ) : (
                      <>
                        <Button
                          variant="commit"
                          onPress={() => {
                            publish.reset();
                            setDecision('approve');
                          }}
                        >
                          {t('mapping.approve')}
                        </Button>
                        <Button
                          variant="secondary"
                          onPress={() => {
                            publish.reset();
                            setDecision('reject');
                          }}
                        >
                          {t('mapping.reject')}
                        </Button>
                      </>
                    )}
                  </div>
                ) : null}
                <div className={styles.scroll}>
                  <SimpleTable<MappingFieldSpec>
                    aria-label={t('mapping.fieldsTitle')}
                    columns={fieldColumns}
                    data={chosen.fields}
                    getRowId={(f) => f.target}
                    getRowLabel={(f) => f.target}
                  />
                </div>
                {chosen.codeMaps.map((m) => (
                  <div key={m.name} className={styles.stack}>
                    <h3 className="ds-caption">{t('mapping.codeTable', { name: m.name })}</h3>
                    <div className={styles.scroll}>
                      <SimpleTable<{ legacy: string; core: string }>
                        aria-label={t('mapping.codeTable', { name: m.name })}
                        data={m.entries}
                        getRowId={(e) => e.legacy}
                        getRowLabel={(e) => e.legacy}
                        columns={[
                          identifierColumn('legacy', t('mapping.columns.legacy'), (e) => e.legacy, {
                            size: 160,
                          }),
                          identifierColumn('core', t('mapping.columns.core'), (e) => e.core, {
                            size: 200,
                          }),
                        ]}
                      />
                    </div>
                  </div>
                ))}
              </Section>

              <Section title={t('mapping.previewTitle')}>
                <p className="ds-caption">{t('mapping.previewHelp')}</p>
                <div className={styles.inline}>
                  <Select
                    label={t('quality.snapshot')}
                    options={snaps.map((s) => ({
                      id: s.snapshotId,
                      label: `${s.source} · ${s.snapshot} v${String(s.version)}`,
                    }))}
                    value={snap}
                    onChange={setSnapshotId}
                  />
                  <TextField
                    label={t('mapping.sample')}
                    value={sample}
                    onChange={setSample}
                    inputMode="numeric"
                  />
                  <Checkbox isSelected={requireClean} onChange={setRequireClean}>
                    {t('mapping.requireClean')}
                  </Checkbox>
                  <Button
                    variant="primary"
                    isLoading={preview.isPending}
                    isDisabled={!snap}
                    onPress={() => {
                      runPreview(chosen);
                    }}
                  >
                    {t('mapping.runPreview')}
                  </Button>
                </div>
                {preview.isError ? <ProblemBanner error={preview.error} /> : null}
                {preview.data ? (
                  <div className={styles.stack}>
                    <div className={styles.grid2}>
                      <KpiTile label={t('mapping.preview.sampled')} value={preview.data.sampled} />
                      <KpiTile label={t('mapping.preview.cleanCount')} value={preview.data.clean} />
                      <KpiTile
                        label={t('mapping.preview.withIssues')}
                        value={preview.data.withIssues}
                      />
                    </div>
                    {preview.data.unmappedCodes.length > 0 ? (
                      <Banner variant="warning" live="none" title={t('mapping.preview.unmapped')}>
                        <ul className={styles.stack}>
                          {preview.data.unmappedCodes.map((u) => (
                            <li key={`${u.codeMap}.${u.value}`}>
                              {t('mapping.preview.unmappedLine', {
                                map: u.codeMap,
                                value: u.value,
                                count: u.count,
                              })}
                            </li>
                          ))}
                        </ul>
                      </Banner>
                    ) : null}
                    <div className={styles.scroll}>
                      <SimpleTable<MappingPreviewItem>
                        aria-label={t('mapping.preview.items')}
                        columns={itemColumns}
                        data={preview.data.items}
                        getRowId={(i) => i.itemHash}
                        getRowLabel={(i) => i.legacyKey}
                      />
                    </div>
                  </div>
                ) : null}
              </Section>

              {decision ? (
                <CommandDialog
                  title={t(`mapping.dialog.${decision}.title`)}
                  lead={t(`mapping.dialog.${decision}.lead`, { name: chosen.name })}
                  submitLabel={t(`mapping.dialog.${decision}.submit`)}
                  tone={decision === 'reject' ? 'danger' : 'brand'}
                  isBusy={publish.isPending}
                  error={publish.error}
                  onClose={() => {
                    setDecision(null);
                  }}
                  onSubmit={() => {
                    send(chosen, decision);
                  }}
                >
                  {decision === 'request' ? null : (
                    <TextField
                      label={t('mapping.comment')}
                      multiline
                      minRows={2}
                      value={comment}
                      onChange={setComment}
                    />
                  )}
                </CommandDialog>
              ) : null}
            </>
          )
        }
      </QueryView>
    </div>
  );
}
