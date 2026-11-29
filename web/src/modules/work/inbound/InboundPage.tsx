import { useEffect, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  EmptyState,
  FileUpload,
  KeyValueList,
  Select,
  StatusPill,
  announce,
  dateColumn,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
  type UploadFile,
} from '../../../design-system';
import { formatBytes } from '../../../format/numbers';
import { downloadArchive } from '../../documents/api';
import { PageHeader, Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import {
  allowedExtensions,
  documentClasses,
  inboundStates,
  maxFileBytes,
  maxFiles,
  readBase64,
  saveText,
  useCanUseInbound,
  useExportInbound,
  useInboundDoc,
  useInboundList,
  useIsInboundManager,
  useReprocessInbound,
  useSubmitInbound,
  type InboundDoc,
  type InboundState,
  type SubmitResult,
} from './api';
import {
  LinkDialog,
  RedactDialog,
  RejectDialog,
  SplitDialog,
  VerifyDialog,
} from './InboundDialogs';
import staff from '../../staff/staff.module.css';
import styles from './inbound.module.css';

const ALL = 'ALL';
type Dialog = 'verify' | 'link' | 'reject' | 'split' | 'redact' | null;

const semanticOf: Record<InboundState, 'success' | 'error' | 'warning' | 'info' | 'disabled'> = {
  QUARANTINED: 'warning',
  CLEAN: 'info',
  INFECTED: 'error',
  VERIFIED: 'success',
  REJECTED: 'disabled',
  SPLIT: 'info',
};

function StatePill({ state }: { state: InboundState }) {
  const { t } = useTranslation('work');
  return <StatusPill semantic={semanticOf[state]} text={t(`inbound.states.${state}`)} />;
}

/** The upload zone: files are read as base64 and sent in one envelope; each is scanned before it is stored. */
function UploadPanel() {
  const { t } = useTranslation('work');
  const { keyFor, release } = useIdempotencyKey();
  const submit = useSubmitInbound();
  const handles = useRef(new Map<string, File>());
  const [files, setFiles] = useState<UploadFile[]>([]);
  const [suggested, setSuggested] = useState<string>(ALL);
  const [result, setResult] = useState<SubmitResult | null>(null);

  const send = async () => {
    const chosen = files
      .map((f) => ({ upload: f, file: handles.current.get(f.id) }))
      .filter((x): x is { upload: UploadFile; file: File } => x.file !== undefined);
    if (chosen.length === 0) return;
    setFiles((list) => list.map((f) => ({ ...f, status: 'uploading' as const })));
    try {
      const encoded = await Promise.all(
        chosen.map(async ({ file }) => ({
          fileName: file.name,
          contentType: file.type || 'application/octet-stream',
          content: await readBase64(file),
        })),
      );
      const body = {
        files: encoded,
        channel: 'STAFF_UPLOAD',
        sender: {},
        envelopeMetadata: {},
        ...(suggested !== ALL ? { suggestedClass: suggested } : {}),
      };
      const fingerprint = {
        names: encoded.map((e) => [e.fileName, e.content.length]),
        suggested,
      };
      const response = await submit.mutateAsync({ body, key: keyFor(fingerprint) });
      release();
      setResult(response);
      setFiles([]);
      handles.current.clear();
      announce(t('inbound.upload.done', { count: response.documentIds.length }));
    } catch {
      setFiles((list) => list.map((f) => ({ ...f, status: 'queued' as const })));
    }
  };

  return (
    <Section family="brand" title={t('inbound.upload.title')}>
      <p className={styles.muted}>
        {t('inbound.upload.lead', { max: formatBytes(maxFileBytes, 'el-GR') })}
      </p>
      <FileUpload
        label={t('inbound.upload.label')}
        files={files}
        accept={allowedExtensions}
        maxSize={maxFileBytes}
        maxFiles={maxFiles}
        onAdd={(added) => {
          setResult(null);
          setFiles((list) => [
            ...list,
            ...added.map((file) => {
              const id = crypto.randomUUID();
              handles.current.set(id, file);
              return {
                id,
                name: file.name,
                size: file.size,
                type: file.type,
                status: 'queued' as const,
              };
            }),
          ]);
        }}
        onRemove={(id) => {
          handles.current.delete(id);
          setFiles((list) => list.filter((f) => f.id !== id));
        }}
      />
      <div className={styles.uploadActions}>
        <Select
          label={t('inbound.upload.suggested')}
          options={[
            { id: ALL, label: t('inbound.upload.noSuggestion') },
            ...documentClasses.map((c) => ({ id: c, label: t(`inbound.classes.${c}`) })),
          ]}
          value={suggested}
          onChange={(v) => {
            if (v) setSuggested(v);
          }}
        />
        <Button
          variant="primary"
          isLoading={submit.isPending}
          isDisabled={files.length === 0}
          onPress={() => void send()}
        >
          {t('inbound.upload.submit', { count: files.length })}
        </Button>
      </div>
      {submit.isError ? (
        <ProblemBanner error={submit.error} title={t('inbound.upload.failed')} />
      ) : null}
      {result ? (
        <Banner
          variant="success"
          title={t('inbound.upload.received', { count: result.documentIds.length })}
        >
          {t('inbound.upload.numbers', { numbers: result.inboundNumbers.join(', ') })}
        </Banner>
      ) : null}
    </Section>
  );
}

/** The selected document: scan verdict, keyed data, link and the commands its state allows. */
function Viewer({ id }: { id: string }) {
  const { t } = useTranslation('work');
  const query = useInboundDoc(id);
  const manager = useIsInboundManager();
  const reprocess = useReprocessInbound();
  const { keyFor, release } = useIdempotencyKey();
  const [dialog, setDialog] = useState<Dialog>(null);
  const [downloadFailed, setDownloadFailed] = useState(false);
  const close = () => {
    setDialog(null);
  };

  return (
    <QueryView query={query}>
      {(doc) => {
        const open = doc.state === 'CLEAN';
        return (
          <div className={styles.viewer}>
            <div className={styles.viewerHead}>
              <span className="ds-mono">{doc.inboundNumber}</span>
              <StatePill state={doc.state} />
              {doc.legalHold ? (
                <StatusPill semantic="locked" text={t('inbound.viewer.hold')} />
              ) : null}
              {doc.redacted ? (
                <StatusPill semantic="info" text={t('inbound.viewer.redacted')} />
              ) : null}
            </div>
            {doc.state === 'INFECTED' ? (
              <Banner variant="danger" title={t('inbound.viewer.infectedTitle')}>
                {t('inbound.viewer.infectedBody', { signature: doc.scanSignature ?? '—' })}
              </Banner>
            ) : null}
            {doc.state === 'REJECTED' && doc.rejectReason ? (
              <Banner variant="warning" title={t('inbound.viewer.rejectedTitle')}>
                {doc.rejectReason}
              </Banner>
            ) : null}
            <KeyValueList
              aria-label={t('inbound.viewer.title')}
              items={[
                { id: 'file', label: t('inbound.viewer.file'), value: doc.fileName },
                {
                  id: 'size',
                  label: t('inbound.viewer.size'),
                  value: `${formatBytes(doc.sizeBytes, 'el-GR')} · ${doc.contentType}`,
                },
                {
                  id: 'hash',
                  label: t('inbound.viewer.hash'),
                  value: doc.contentHash,
                  kind: 'mono',
                },
                {
                  id: 'scan',
                  label: t('inbound.viewer.scan'),
                  value: [doc.scanVerdict, doc.scanner].filter(Boolean).join(' · ') || null,
                },
                {
                  id: 'channel',
                  label: t('inbound.viewer.channel'),
                  value: doc.channel,
                  kind: 'mono',
                },
                {
                  id: 'class',
                  label: t('inbound.viewer.class'),
                  value: doc.documentClass
                    ? t(`inbound.classes.${doc.documentClass}`, { defaultValue: doc.documentClass })
                    : doc.suggestedClass
                      ? t('inbound.viewer.suggested', {
                          class: t(`inbound.classes.${doc.suggestedClass}`, {
                            defaultValue: doc.suggestedClass,
                          }),
                        })
                      : null,
                },
                {
                  id: 'object',
                  label: t('inbound.viewer.object'),
                  value: doc.objectRef,
                  kind: 'mono',
                },
                { id: 'pages', label: t('inbound.viewer.pages'), value: doc.pageRange },
                ...Object.entries(doc.keyedData).map(([k, v]) => ({
                  id: `data-${k}`,
                  label: t(`inbound.data.${k}`, { defaultValue: k }),
                  value: String(v),
                })),
                { id: 'by', label: t('inbound.viewer.verifiedBy'), value: doc.verifiedBy },
              ]}
            />
            <div className={styles.row}>
              <Button
                variant="primary"
                isDisabled={!open}
                onPress={() => {
                  setDialog('verify');
                }}
              >
                {t('inbound.actions.verify')}
              </Button>
              <Button
                variant="secondary"
                isDisabled={!['CLEAN', 'VERIFIED'].includes(doc.state)}
                onPress={() => {
                  setDialog('link');
                }}
              >
                {t(doc.objectRef ? 'inbound.actions.relink' : 'inbound.actions.link')}
              </Button>
              <Button
                variant="secondary"
                isDisabled={!open}
                onPress={() => {
                  setDialog('split');
                }}
              >
                {t('inbound.actions.split')}
              </Button>
              <Button
                variant="danger"
                isDisabled={!['CLEAN', 'QUARANTINED', 'INFECTED'].includes(doc.state)}
                onPress={() => {
                  setDialog('reject');
                }}
              >
                {t('inbound.actions.reject')}
              </Button>
              <Button
                variant="secondary"
                isDisabled={!['QUARANTINED', 'INFECTED'].includes(doc.state)}
                isLoading={reprocess.isPending}
                onPress={() => {
                  const body = { id: doc.id };
                  reprocess.mutate(
                    { body, key: keyFor(body) },
                    {
                      onSuccess: () => {
                        release();
                        announce(t('inbound.reprocess.done', { number: doc.inboundNumber }));
                      },
                    },
                  );
                }}
              >
                {t('inbound.actions.reprocess')}
              </Button>
              {manager ? (
                <Button
                  variant="secondary"
                  isDisabled={doc.archiveId === null || doc.archiveId === undefined}
                  onPress={() => {
                    setDialog('redact');
                  }}
                >
                  {t('inbound.actions.redact')}
                </Button>
              ) : null}
              {doc.archiveId ? (
                <Button
                  variant="link"
                  onPress={() => {
                    setDownloadFailed(false);
                    downloadArchive(doc.archiveId ?? '', doc.fileName).catch(() => {
                      setDownloadFailed(true);
                    });
                  }}
                >
                  {t('inbound.actions.download')}
                </Button>
              ) : null}
              {doc.redactedArchiveId ? (
                <Button
                  variant="link"
                  onPress={() => {
                    setDownloadFailed(false);
                    downloadArchive(doc.redactedArchiveId ?? '', `redacted-${doc.fileName}`).catch(
                      () => {
                        setDownloadFailed(true);
                      },
                    );
                  }}
                >
                  {t('inbound.actions.downloadRedacted')}
                </Button>
              ) : null}
            </div>
            {downloadFailed ? (
              <Banner variant="danger" title={t('inbound.viewer.downloadFailed')} />
            ) : null}
            {reprocess.isError ? (
              <ProblemBanner error={reprocess.error} title={t('inbound.reprocess.failed')} />
            ) : null}
            {dialog === 'verify' ? <VerifyDialog doc={doc} onClose={close} /> : null}
            {dialog === 'link' ? <LinkDialog doc={doc} onClose={close} /> : null}
            {dialog === 'split' ? <SplitDialog doc={doc} onClose={close} /> : null}
            {dialog === 'reject' ? <RejectDialog doc={doc} onClose={close} /> : null}
            {dialog === 'redact' ? <RedactDialog doc={doc} onClose={close} /> : null}
          </div>
        );
      }}
    </QueryView>
  );
}

/**
 * Inbound document intake (BO-WRK-12): upload with a malware scan, the queue, a viewer with manual keying (no OCR,
 * D-USR-03) and the verify, link, split, reject, redact and reprocess commands of wrk.InboundDocument.*.
 * TODO(hardening): no in-page preview of the stored bytes (download only); the claim link takes a claim id (no claim search yet).
 */
export function InboundPage() {
  const { t } = useTranslation('work');
  const allowed = useCanUseInbound();
  const manager = useIsInboundManager();
  const [state, setState] = useState<string>(ALL);
  const [selected, setSelected] = useState<string | null>(null);
  const query = useInboundList(state === ALL ? null : (state as InboundState));
  const exporter = useExportInbound();
  const { keyFor } = useIdempotencyKey();
  const viewerRef = useRef<HTMLDivElement>(null);

  // On a narrow screen the viewer sits far below the queue: bring it into view when a document is picked.
  useEffect(() => {
    if (selected) viewerRef.current?.scrollIntoView({ block: 'start', behavior: 'smooth' });
  }, [selected]);

  const columns = useMemo<DataColumn<InboundDoc>[]>(
    () => [
      identifierColumn<InboundDoc>('number', t('inbound.columns.number'), (d) => d.inboundNumber, {
        size: 210,
      }),
      textColumn<InboundDoc>('file', t('inbound.columns.file'), (d) => d.fileName, { size: 240 }),
      statusColumn<InboundDoc>(
        'state',
        t('inbound.columns.state'),
        (d) => d.state,
        (d) => <StatePill state={d.state} />,
      ),
      textColumn<InboundDoc>('class', t('inbound.columns.class'), (d) =>
        d.documentClass
          ? t(`inbound.classes.${d.documentClass}`, { defaultValue: d.documentClass })
          : null,
      ),
      identifierColumn<InboundDoc>(
        'object',
        t('inbound.columns.object'),
        (d) => d.objectRef ?? null,
      ),
      dateColumn<InboundDoc>('created', t('inbound.columns.created'), (d) => d.createdAt),
    ],
    [t],
  );

  if (!allowed) {
    return (
      <div className={staff.page}>
        <PageHeader variant="landing" title={t('inbound.title')} overline={t('inbound.overline')} />
        <Banner variant="warning" title={t('inbound.forbidden')} />
      </div>
    );
  }

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        title={t('inbound.title')}
        overline={t('inbound.overline')}
        description={t('inbound.lead')}
      />
      <UploadPanel />
      <Section
        family="teal"
        title={t('inbound.queue.title')}
        actions={
          manager ? (
            <Button
              variant="secondary"
              size="sm"
              isLoading={exporter.isPending}
              onPress={() => {
                const s = state === ALL ? null : (state as InboundState);
                exporter.mutate(
                  { state: s, key: keyFor({ s, at: Date.now() }) },
                  {
                    onSuccess: (r) => {
                      saveText(r.document.fileName, r.document.contentType, r.document.content);
                    },
                  },
                );
              }}
            >
              {t('inbound.queue.export')}
            </Button>
          ) : undefined
        }
      >
        <Select
          label={t('inbound.queue.filter')}
          options={[
            { id: ALL, label: t('inbound.queue.all') },
            ...inboundStates.map((s) => ({ id: s, label: t(`inbound.states.${s}`) })),
          ]}
          value={state}
          onChange={(v) => {
            if (v) {
              setState(v);
              setSelected(null);
            }
          }}
        />
        {exporter.isError ? (
          <ProblemBanner error={exporter.error} title={t('inbound.queue.exportFailed')} />
        ) : null}
        <QueryView query={query}>
          {({ documents }) => (
            <>
              <SimpleTable<InboundDoc>
                aria-label={t('inbound.queue.title')}
                columns={columns}
                data={documents}
                getRowId={(d) => d.id}
                getRowLabel={(d) => d.inboundNumber}
                onOpen={(d) => {
                  setSelected(d.id);
                }}
                openOnClick
                emptyState={
                  <EmptyState
                    kind="first-use"
                    illustration={<></>}
                    headingLevel={3}
                    headline={t('inbound.queue.emptyTitle')}
                    description={t('inbound.queue.emptyBody')}
                  />
                }
              />
              {query.hasNextPage ? (
                <div className={styles.loadMore}>
                  <Button
                    variant="secondary"
                    isLoading={query.isFetchingNextPage}
                    onPress={() => void query.fetchNextPage()}
                  >
                    {t('inbound.queue.loadMore')}
                  </Button>
                </div>
              ) : null}
            </>
          )}
        </QueryView>
      </Section>
      <div ref={viewerRef} className={styles.viewerAnchor}>
        <Section family="plum" title={t('inbound.viewer.title')}>
          {selected ? (
            <Viewer key={selected} id={selected} />
          ) : (
            <p className={styles.muted}>{t('inbound.viewer.pick')}</p>
          )}
        </Section>
      </div>
    </div>
  );
}
