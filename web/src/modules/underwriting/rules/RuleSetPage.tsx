import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  Tabs,
  announce,
  toast,
  useTabSearchParam,
  type TabItem,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import styles from '../../staff/staff.module.css';
import {
  draftRuleSet,
  editRuleSet,
  exportRuleSet,
  ruleSetKeys,
  useRuleSet,
  type RuleSetAuthoringResponse,
  type RuleSetEditPatch,
} from './api';
import { ChecksPanel, SimulatePanel } from './ChecksPanel';
import { AddRuleDialog, DecisionTable } from './DecisionTable';
import { cellKey, patchesOf, type DirtyCells } from './decisionTableModel';
import { ruleSetPath } from './ruleSetPath';
import { RuleSetStatusPill } from './RuleSetStatusPill';
import { DecideDialog, ScheduleDialog, SubmitDialog } from './ReleaseDialogs';
import local from './rules.module.css';
import { AddTestCaseDialog, TestCasesPanel } from './TestCasesPanel';

type Dialog = 'addRule' | 'addTest' | 'submit' | 'decide' | 'schedule' | null;

function useEdit(code: string, version: string, recordVersion: number, onSaved: () => void) {
  const { t } = useTranslation('underwriting');
  const client = useQueryClient();
  const { keyFor, release } = useIdempotencyKey();
  return useMutation({
    mutationFn: (patches: RuleSetEditPatch[]) => {
      const body = { ruleSetCode: code, version, recordVersion, patches };
      return editRuleSet(body, keyFor(body));
    },
    onSuccess: async (response) => {
      release();
      client.setQueryData<RuleSetAuthoringResponse>(ruleSetKeys.one(code, version), response);
      await client.invalidateQueries({ queryKey: [...ruleSetKeys.all, 'list'] });
      announce(t('rules.edit.saved'));
      toast.success({ title: t('rules.edit.saved') });
      onSaved();
    },
  });
}

function Body({ data }: { data: RuleSetAuthoringResponse }) {
  const { t } = useTranslation('underwriting');
  const navigate = useNavigate();
  const client = useQueryClient();
  const { version: detail, validation } = data;
  const { definition } = detail;
  const code = detail.ruleSetCode;
  const version = detail.version;
  const isDraft = detail.status === 'Draft';
  const [tab, setTab] = useTabSearchParam('tab', 'table');
  const [dirty, setDirty] = useState<DirtyCells>({});
  const [dialog, setDialog] = useState<Dialog>(null);
  const edit = useEdit(code, version, detail.recordVersion ?? 0, () => {
    setDirty({});
    setDialog(null);
  });
  const draftKey = useIdempotencyKey();
  const newDraft = useMutation({
    mutationFn: () => {
      const body = { ruleSetCode: code, fromVersion: version };
      return draftRuleSet(body, draftKey.keyFor(body));
    },
    onSuccess: async (response) => {
      draftKey.release();
      await client.invalidateQueries({ queryKey: ruleSetKeys.all });
      toast.success({ title: t('rules.draft.done') });
      void navigate(ruleSetPath(response.version.ruleSetCode, response.version.version));
    },
  });
  const exportDoc = useMutation({
    mutationFn: () => exportRuleSet(code, version),
    onSuccess: ({ document }) => {
      const url = URL.createObjectURL(
        new Blob([JSON.stringify(document, null, 2)], { type: 'application/json' }),
      );
      const link = window.document.createElement('a');
      link.href = url;
      link.download = `${code}-${version}.json`;
      link.click();
      URL.revokeObjectURL(url);
    },
  });
  const dirtyCount = Object.keys(dirty).length;
  const pending = patchesOf(definition, dirty);

  const tabs: TabItem[] = [
    { id: 'table', label: t('rules.tabs.table'), count: definition.rules.length },
    { id: 'tests', label: t('rules.tabs.tests'), count: definition.testCases.length },
    {
      id: 'checks',
      label: t('rules.tabs.checks'),
      errorCount: validation.valid ? 0 : validation.issues.length || 1,
    },
    { id: 'simulate', label: t('rules.tabs.simulate') },
    { id: 'release', label: t('rules.tabs.release') },
  ];

  return (
    <div className={styles.page}>
      <PageHeader
        overline={t('rules.title')}
        title={code}
        recordId={t('rules.versionLabel', { version })}
        subtitle={<RuleSetStatusPill status={detail.status} />}
        facts={[
          { id: 'product', label: t('rules.columns.product'), value: detail.productCode },
          {
            id: 'checkpoint',
            label: t('rules.columns.checkpoint'),
            value: t(`rules.checkpoint.${String(detail.checkpoint)}`, {
              defaultValue: detail.checkpoint,
            }),
          },
          { id: 'from', label: t('rules.columns.effectiveFrom'), value: detail.effectiveFrom },
          {
            id: 'data',
            label: t('rules.columns.data'),
            value:
              detail.dataStatus === 'ILLUSTRATIVE_TEST_DATA'
                ? t('rules.illustrative')
                : detail.dataStatus,
          },
        ]}
        actions={
          <>
            <LinkButton variant="secondary" to="/underwriting/rules">
              {t('rules.back')}
            </LinkButton>
            <Button
              variant="secondary"
              isLoading={exportDoc.isPending}
              onPress={() => {
                exportDoc.mutate();
              }}
            >
              {t('rules.export')}
            </Button>
            <Button
              variant="secondary"
              isLoading={newDraft.isPending}
              onPress={() => {
                newDraft.mutate();
              }}
            >
              {t('rules.draft.open')}
            </Button>
            {isDraft ? (
              <Button
                variant="primary"
                disabledReason={
                  dirtyCount > 0
                    ? t('rules.release.saveFirst')
                    : !validation.valid
                      ? t('rules.release.notValid')
                      : ''
                }
                onPress={() => {
                  setDialog('submit');
                }}
              >
                {t('rules.release.submit.open')}
              </Button>
            ) : null}
            {detail.status === 'Submitted' ? (
              <Button
                variant="primary"
                onPress={() => {
                  setDialog('decide');
                }}
              >
                {t('rules.release.decide.open')}
              </Button>
            ) : null}
            {detail.status === 'Approved' ? (
              <Button
                variant="primary"
                onPress={() => {
                  setDialog('schedule');
                }}
              >
                {t('rules.release.schedule.open')}
              </Button>
            ) : null}
          </>
        }
      />
      {newDraft.isError ? (
        <ProblemBanner error={newDraft.error} title={t('rules.draft.failed')} />
      ) : null}
      {exportDoc.isError ? (
        <ProblemBanner error={exportDoc.error} title={t('rules.exportFailed')} />
      ) : null}
      {!isDraft ? (
        <Banner variant="info" title={t('rules.readOnly.title')} live="none">
          {t('rules.readOnly.body', { status: t(`rules.status.${detail.status}`) })}
        </Banner>
      ) : null}
      <Tabs
        items={tabs}
        aria-label={t('rules.tabs.label')}
        selectedKey={tab ?? 'table'}
        onSelectionChange={setTab}
      >
        {(item) => {
          switch (item.id) {
            case 'tests':
              return (
                <Section
                  family="brand"
                  title={t('rules.tabs.tests')}
                  actions={
                    isDraft ? (
                      <Button
                        variant="secondary"
                        onPress={() => {
                          setDialog('addTest');
                        }}
                      >
                        {t('rules.testCases.add')}
                      </Button>
                    ) : null
                  }
                >
                  {edit.isError && dialog === null ? (
                    <ProblemBanner error={edit.error} title={t('rules.edit.failed')} />
                  ) : null}
                  <TestCasesPanel
                    definition={definition}
                    editable={isDraft}
                    onRemove={(name) => {
                      edit.mutate([{ op: 'REMOVE_TEST_CASE', testCaseName: name }]);
                    }}
                  />
                </Section>
              );
            case 'checks':
              return (
                <Section family="ai" title={t('rules.tabs.checks')}>
                  <ChecksPanel code={code} version={version} initial={validation} />
                </Section>
              );
            case 'simulate':
              return (
                <Section family="ai" title={t('rules.tabs.simulate')}>
                  <SimulatePanel code={code} version={version} />
                </Section>
              );
            case 'release':
              return (
                <Section family="brand" title={t('rules.tabs.release')}>
                  <dl className={local.stack}>
                    <div>
                      <dt className={local.hint}>{t('rules.history.created')}</dt>
                      <dd>
                        {detail.createdBy} · {detail.createdAt}
                      </dd>
                    </div>
                    <div>
                      <dt className={local.hint}>{t('rules.history.submitted')}</dt>
                      <dd>
                        {detail.submittedBy
                          ? `${detail.submittedBy} · ${detail.submittedAt ?? ''}`
                          : t('rules.history.none')}
                      </dd>
                    </div>
                    <div>
                      <dt className={local.hint}>{t('rules.history.decided')}</dt>
                      <dd>
                        {detail.decidedBy
                          ? `${detail.decidedBy} · ${detail.decidedAt ?? ''}`
                          : t('rules.history.none')}
                        {detail.decisionReason ? ` — ${detail.decisionReason}` : ''}
                      </dd>
                    </div>
                    <div>
                      <dt className={local.hint}>{t('rules.history.hash')}</dt>
                      <dd className={local.code}>{detail.contentHash}</dd>
                    </div>
                  </dl>
                </Section>
              );
            default:
              return (
                <Section
                  family="brand"
                  title={t('rules.tabs.table')}
                  meta={definition.hitPolicy}
                  actions={
                    isDraft ? (
                      <Button
                        variant="secondary"
                        onPress={() => {
                          setDialog('addRule');
                        }}
                      >
                        {t('rules.addRule.open')}
                      </Button>
                    ) : null
                  }
                >
                  <div className={local.stack}>
                    {isDraft ? (
                      <div className={local.toolbar}>
                        <p className={local.hint}>
                          {dirtyCount > 0
                            ? t('rules.edit.unsaved', { count: pending.length })
                            : t('rules.edit.hint')}
                        </p>
                        <div className={local.toolbarGroup}>
                          <Button
                            variant="ghost"
                            isDisabled={dirtyCount === 0}
                            onPress={() => {
                              setDirty({});
                            }}
                          >
                            {t('rules.edit.discard')}
                          </Button>
                          <Button
                            variant="primary"
                            isLoading={edit.isPending}
                            isDisabled={pending.length === 0}
                            onPress={() => {
                              edit.mutate(pending);
                            }}
                          >
                            {t('rules.edit.save')}
                          </Button>
                        </div>
                      </div>
                    ) : null}
                    {edit.isError && dialog === null ? (
                      <ProblemBanner error={edit.error} title={t('rules.edit.failed')} />
                    ) : null}
                    <DecisionTable
                      definition={definition}
                      editable={isDraft}
                      dirty={dirty}
                      onCell={(ruleId, column, shown) => {
                        setDirty((previous) => ({ ...previous, [cellKey(ruleId, column)]: shown }));
                      }}
                      onRemove={(ruleId) => {
                        edit.mutate([{ op: 'REMOVE_RULE', ruleId }]);
                      }}
                    />
                    <p className={local.hint}>{definition.note}</p>
                  </div>
                </Section>
              );
          }
        }}
      </Tabs>
      {dialog === 'addRule' ? (
        <AddRuleDialog
          definition={definition}
          isBusy={edit.isPending}
          error={edit.isError ? edit.error : null}
          onAdd={(rule) => {
            edit.mutate([{ op: 'ADD_RULE', rule }]);
          }}
          onClose={() => {
            setDialog(null);
            edit.reset();
          }}
        />
      ) : null}
      {dialog === 'addTest' ? (
        <AddTestCaseDialog
          isBusy={edit.isPending}
          error={edit.isError ? edit.error : null}
          onAdd={(testCase) => {
            edit.mutate([{ op: 'ADD_TEST_CASE', testCase }]);
          }}
          onClose={() => {
            setDialog(null);
            edit.reset();
          }}
        />
      ) : null}
      {dialog === 'submit' ? (
        <SubmitDialog
          code={code}
          version={version}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
      {dialog === 'decide' ? (
        <DecideDialog
          code={code}
          version={version}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
      {dialog === 'schedule' ? (
        <ScheduleDialog
          code={code}
          version={version}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
    </div>
  );
}

/** BO-UW-15: one rule-set version, its decision table, tests, checks, simulation and release. */
export function RuleSetPage() {
  const { t } = useTranslation('underwriting');
  const { code = '', version = '' } = useParams();
  const query = useRuleSet(code, version);
  return (
    <QueryView query={query} notFoundMessage={t('rules.notFound')}>
      {(data) => <Body key={`${data.version.ruleSetCode}@${data.version.version}`} data={data} />}
    </QueryView>
  );
}
