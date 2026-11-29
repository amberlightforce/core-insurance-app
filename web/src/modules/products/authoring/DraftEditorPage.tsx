import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import { isApiError } from '../../../api/client';
import type { ChangeSetCreateResponse, ChangeSetPatchOperation } from '../../../api/types';
import {
  Banner,
  Button,
  StatusPill,
  Tabs,
  announce,
  useTabSearchParam,
  type TabItem,
} from '../../../design-system';
import staffStyles from '../../staff/staff.module.css';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import { useChangeSet, useEditChangeSet, useRevertEdit } from './api';
import styles from './authoring.module.css';
import { AbandonDialog, ImportDialog, RebaseDialog } from './Dialogs';
import { NodeForm } from './NodeForm';
import { nodeForPath, productNode, treeOf, type Group, type TreeNode } from './nodes';
import { DiffPanel, FindingsPanel, HistoryPanel } from './Panels';
import type { Json } from './pointer';

const groups: Group[] = ['elements', 'coverages', 'chargeTypes'];

function Tree({
  tree,
  selected,
  flagged,
  onSelect,
}: {
  tree: Record<Group, TreeNode[]>;
  selected: string;
  flagged: Set<string>;
  onSelect: (id: string) => void;
}) {
  const { t, i18n } = useTranslation('products');
  const el = i18n.language.startsWith('el');
  const button = (n: TreeNode, label: string) => (
    <li key={n.id}>
      <button
        type="button"
        className={styles.node}
        aria-current={selected === n.id}
        onClick={() => {
          onSelect(n.id);
        }}
      >
        <span className={styles.nodeCode}>
          {label}
          {flagged.has(n.id) ? (
            <span className={styles.badge} aria-label={t('authoring.tree.hasFindings')}>
              !
            </span>
          ) : null}
        </span>
        {n.name ? <span className="ds-caption">{el ? n.name.el : n.name.en}</span> : null}
      </button>
    </li>
  );
  return (
    <nav aria-label={t('authoring.tree.label')}>
      <ul className={styles.tree}>
        <li>
          <ul className={styles.nodeList}>{button(productNode, t('authoring.tree.product'))}</ul>
        </li>
        {groups.map((g) => (
          <li key={g}>
            <h3 className={styles.groupTitle}>
              {t(`authoring.tree.${g}`)} ({tree[g].length})
            </h3>
            <ul className={styles.nodeList}>{tree[g].map((n) => button(n, n.code))}</ul>
          </li>
        ))}
      </ul>
    </nav>
  );
}

function Editor({ data }: { data: ChangeSetCreateResponse }) {
  const { t, i18n } = useTranslation('products');
  const navigate = useNavigate();
  const { changeSetState: state, validation } = data;
  const draft = state.draft as unknown as Json;
  const tree = useMemo(() => treeOf(draft), [draft]);
  const [selectedId, setSelectedId] = useState('product');
  const [panel, setPanel] = useTabSearchParam('panel', 'findings');
  const [dialog, setDialog] = useState<'rebase' | 'abandon' | 'import' | null>(null);
  const [failure, setFailure] = useState<unknown>(null);
  const [busyEdit, setBusyEdit] = useState<string | null>(null);
  const edit = useEditChangeSet();
  const revert = useRevertEdit();
  const { keyFor, release } = useIdempotencyKey();
  const el = i18n.language.startsWith('el');

  const open = state.status === 'OPEN';
  const target = { changeSetId: state.changeSetId, recordVersion: state.recordVersion };
  const all = [productNode, ...groups.flatMap((g) => tree[g])];
  const selected = all.find((n) => n.id === selectedId) ?? productNode;
  const flagged = new Set(
    validation.findings.flatMap((f) => {
      const n = nodeForPath(tree, f.path);
      return n ? [n.id] : [];
    }),
  );
  const hereFindings = validation.findings
    .filter((f) => nodeForPath(tree, f.path)?.id === selected.id)
    .map((f) => `${f.code}: ${f.message}`);
  const select = (path: string) => {
    const n = nodeForPath(tree, path);
    if (n) setSelectedId(n.id);
  };

  const stale = isApiError(failure) && failure.problem.code === 'PFC-ERR-STALE';

  const save = async (edits: ChangeSetPatchOperation[]) => {
    setFailure(null);
    const request = { ...target, edits };
    try {
      await edit.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('authoring.saved'));
    } catch (e) {
      setFailure(e);
    }
  };
  const undo = async (editId: string) => {
    setFailure(null);
    setBusyEdit(editId);
    const request = { ...target, editId };
    try {
      await revert.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('authoring.history.reverted'));
    } catch (e) {
      setFailure(e);
    } finally {
      setBusyEdit(null);
    }
  };

  const panels: TabItem[] = [
    {
      id: 'findings',
      label: `${t('authoring.tabs.findings')} (${String(validation.findings.length)})`,
    },
    { id: 'history', label: `${t('authoring.tabs.history')} (${String(state.editCount)})` },
    { id: 'diff', label: t('authoring.tabs.diff') },
  ];
  const submitUrl = `/products/releases?tab=release&changeSet=${state.changeSetId}&recordVersion=${String(state.recordVersion)}`;

  return (
    <div className={staffStyles.page}>
      <PageHeader
        overline={t('authoring.overline')}
        title={t('authoring.title', { product: state.productCode })}
        recordId={state.changeSetId}
        subtitle={
          <>
            <StatusPill
              semantic={
                open ? 'pending-approval' : state.status === 'SUBMITTED' ? 'info' : 'locked'
              }
              text={t(`authoring.status.${state.status}`)}
              announceChanges={false}
            />
            <StatusPill
              semantic={validation.clean ? 'success' : 'warning'}
              text={
                validation.clean
                  ? t('authoring.lint.cleanShort')
                  : t('authoring.lint.count', { count: validation.findings.length })
              }
              announceChanges={false}
            />
          </>
        }
        facts={[
          { id: 'base', label: t('authoring.base'), value: state.baseVersion },
          { id: 'rv', label: t('authoring.recordVersion'), value: String(state.recordVersion) },
        ]}
        actions={
          <>
            <LinkButton variant="secondary" to={`/products/${state.productCode}`}>
              {t('authoring.backToProduct')}
            </LinkButton>
            {open ? (
              <>
                <Button
                  variant="secondary"
                  onPress={() => {
                    setDialog('import');
                  }}
                >
                  {t('authoring.import.open')}
                </Button>
                <Button
                  variant="secondary"
                  onPress={() => {
                    setDialog('rebase');
                  }}
                >
                  {t('authoring.rebase.open')}
                </Button>
                <Button
                  variant="secondary"
                  onPress={() => {
                    setDialog('abandon');
                  }}
                >
                  {t('authoring.abandon.open')}
                </Button>
                <LinkButton variant="primary" to={submitUrl}>
                  {t('authoring.submit')}
                </LinkButton>
              </>
            ) : null}
          </>
        }
      />
      {!open ? <Banner variant="info" title={t(`authoring.readOnly.${state.status}`)} /> : null}
      {stale ? (
        <Banner
          variant="warning"
          live="alert"
          title={t('authoring.stale.title')}
          actions={
            <Button
              variant="secondary"
              size="sm"
              onPress={() => {
                window.location.reload();
              }}
            >
              {t('authoring.stale.reload')}
            </Button>
          }
        >
          <p>{t('authoring.stale.body')}</p>
        </Banner>
      ) : failure ? (
        <ProblemBanner error={failure} title={t('authoring.failed')} />
      ) : null}
      <div className={styles.layout}>
        <Section title={t('authoring.tree.title')} headingLevel={2}>
          <Tree tree={tree} selected={selected.id} flagged={flagged} onSelect={setSelectedId} />
        </Section>
        <Section
          title={
            selected.kind === 'product'
              ? t('authoring.tree.product')
              : `${t(`authoring.kind.${selected.kind}`)} ${selected.code}`
          }
          meta={selected.name ? (el ? selected.name.el : selected.name.en) : undefined}
          family="brand"
        >
          <NodeForm
            key={`${selected.id}:${String(state.recordVersion)}`}
            draft={draft}
            node={selected}
            isReadOnly={!open}
            isBusy={edit.isPending}
            findings={hereFindings}
            onSave={(ops) => void save(ops)}
          />
        </Section>
        <div className={styles.side}>
          <Section title={t('authoring.panels')}>
            <Tabs
              aria-label={t('authoring.panels')}
              items={panels}
              {...(panel ? { selectedKey: panel } : {})}
              onSelectionChange={setPanel}
            >
              {(item) =>
                item.id === 'history' ? (
                  <HistoryPanel
                    history={state.history ?? []}
                    canRevert={open}
                    busyId={busyEdit}
                    onRevert={(id) => void undo(id)}
                  />
                ) : item.id === 'diff' ? (
                  <DiffPanel
                    product={state.productCode}
                    baseVersion={state.baseVersion}
                    draft={draft}
                    onSelect={select}
                  />
                ) : (
                  <FindingsPanel
                    findings={validation.findings}
                    onSelect={(p) => {
                      select(p);
                    }}
                  />
                )
              }
            </Tabs>
          </Section>
        </div>
      </div>
      {dialog === 'abandon' ? (
        <AbandonDialog
          target={target}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
      {dialog === 'rebase' ? (
        <RebaseDialog
          target={target}
          product={state.productCode}
          baseVersion={state.baseVersion}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
      {dialog === 'import' ? (
        <ImportDialog
          product={state.productCode}
          baseVersion={state.baseVersion}
          onClose={() => {
            setDialog(null);
          }}
          onImported={(id) => {
            setDialog(null);
            void navigate(`/products/${state.productCode}/drafts/${id}`);
          }}
        />
      ) : null}
    </div>
  );
}

/** BO-PFC-11: the change-set editor. A tree of the product's parts, a form per node, lint findings, edit history and the diff against the base. */
export function DraftEditorPage() {
  const { t } = useTranslation('products');
  const { id } = useParams();
  const query = useChangeSet(id);
  return (
    <QueryView query={query} notFoundMessage={t('authoring.notFound')}>
      {(data) => <Editor data={data} />}
    </QueryView>
  );
}
