import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Button,
  EmptyState,
  SearchField,
  Select,
  Tabs,
  TextField,
  announce,
  dateColumn,
  identifierColumn,
  statusColumn,
  textColumn,
  toast,
  useTabSearchParam,
  type DataColumn,
  type TabItem,
} from '../../../design-system';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { UwActionDialog } from '../workbench/UwActionDialog';
import {
  createRuleSet,
  ruleSetKeys,
  ruleSetStatuses,
  useRuleSetList,
  type RuleSetVersionSummary,
} from './api';
import { IssueTypesTab } from './IssueTypesTab';
import local from './rules.module.css';
import { RuleSetStatusPill } from './RuleSetStatusPill';

const checkpoints = ['PRE_QUOTE', 'PRE_BIND'] as const;

export const ruleSetPath = (code: string, version: string) =>
  `/underwriting/rules/${encodeURIComponent(code)}/${encodeURIComponent(version)}`;

function NewRuleSetDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation('underwriting');
  const navigate = useNavigate();
  const client = useQueryClient();
  const { keyFor, release } = useIdempotencyKey();
  const [code, setCode] = useState('');
  const [product, setProduct] = useState('MOTOR-GR');
  const [checkpoint, setCheckpoint] = useState<string>('PRE_BIND');
  const [tried, setTried] = useState(false);
  const mutation = useMutation({
    mutationFn: (body: Parameters<typeof createRuleSet>[0]) => createRuleSet(body, keyFor(body)),
    onSuccess: async (response) => {
      release();
      await client.invalidateQueries({ queryKey: ruleSetKeys.all });
      announce(t('rules.create.done'));
      toast.success({ title: t('rules.create.done') });
      onClose();
      void navigate(ruleSetPath(response.version.ruleSetCode, response.version.version));
    },
  });
  const codeInvalid = !/^[A-Za-z0-9][A-Za-z0-9_-]{1,63}$/.test(code.trim());
  const submit = () => {
    setTried(true);
    if (codeInvalid || product.trim() === '') return;
    mutation.mutate({ ruleSetCode: code.trim(), productCode: product.trim(), checkpoint });
  };
  return (
    <UwActionDialog
      title={t('rules.create.title')}
      lead={t('rules.create.lead')}
      submitLabel={t('rules.create.submit')}
      failedTitle={t('rules.create.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={submit}
      onClose={onClose}
    >
      <TextField
        label={t('rules.create.code')}
        isRequired
        autoFocus
        value={code}
        onChange={setCode}
        helperText={t('rules.create.codeHelp')}
        errorMessage={tried && codeInvalid ? t('rules.create.codeInvalid') : undefined}
      />
      <TextField
        label={t('rules.create.product')}
        isRequired
        value={product}
        onChange={setProduct}
        errorMessage={
          tried && product.trim() === '' ? t('rules.create.productRequired') : undefined
        }
      />
      <Select
        label={t('rules.create.checkpoint')}
        value={checkpoint}
        onChange={(value) => {
          if (value) setCheckpoint(value);
        }}
        options={checkpoints.map((id) => ({ id, label: t(`rules.checkpoint.${id}`) }))}
      />
    </UwActionDialog>
  );
}

function RuleSetsTab() {
  const { t } = useTranslation('underwriting');
  const navigate = useNavigate();
  const [text, setText] = useState('');
  const [status, setStatus] = useState('');
  const [creating, setCreating] = useState(false);
  const query = useRuleSetList(text.trim(), status);
  const columns = useMemo<DataColumn<RuleSetVersionSummary>[]>(
    () => [
      identifierColumn<RuleSetVersionSummary>(
        'code',
        t('rules.columns.code'),
        (v) => v.ruleSetCode,
        { size: 190 },
      ),
      identifierColumn<RuleSetVersionSummary>(
        'version',
        t('rules.columns.version'),
        (v) => v.version,
        { size: 100 },
      ),
      statusColumn<RuleSetVersionSummary>(
        'status',
        t('rules.columns.status'),
        (v) => v.status,
        (v) => <RuleSetStatusPill status={v.status} />,
      ),
      textColumn<RuleSetVersionSummary>(
        'product',
        t('rules.columns.product'),
        (v) => v.productCode,
      ),
      textColumn<RuleSetVersionSummary>('checkpoint', t('rules.columns.checkpoint'), (v) =>
        t(`rules.checkpoint.${v.checkpoint}`, { defaultValue: v.checkpoint }),
      ),
      dateColumn<RuleSetVersionSummary>(
        'from',
        t('rules.columns.effectiveFrom'),
        (v) => v.effectiveFrom,
      ),
      textColumn<RuleSetVersionSummary>('rules', t('rules.columns.rules'), (v) =>
        t('rules.columns.rulesValue', { rules: v.ruleCount, tests: v.testCaseCount }),
      ),
      textColumn<RuleSetVersionSummary>('data', t('rules.columns.data'), (v) =>
        v.dataStatus === 'ILLUSTRATIVE_TEST_DATA' ? t('rules.illustrative') : v.dataStatus,
      ),
    ],
    [t],
  );
  return (
    <Section
      family="brand"
      title={t('rules.sets.title')}
      actions={
        <Button
          variant="primary"
          onPress={() => {
            setCreating(true);
          }}
        >
          {t('rules.create.open')}
        </Button>
      }
    >
      <div className={local.filters}>
        <div className={local.filterField}>
          <SearchField
            label={t('rules.filters.search')}
            value={text}
            onChange={setText}
            placeholder={t('rules.filters.searchPlaceholder')}
          />
        </div>
        <div className={local.filterField}>
          <Select
            label={t('rules.filters.status')}
            value={status === '' ? 'ALL' : status}
            onChange={(value) => {
              setStatus(value === null || value === 'ALL' ? '' : value);
            }}
            options={[
              { id: 'ALL', label: t('rules.filters.allStatuses') },
              ...ruleSetStatuses.map((id) => ({ id, label: t(`rules.status.${id}`) })),
            ]}
          />
        </div>
      </div>
      <QueryView query={query}>
        {(items) =>
          items.length === 0 ? (
            <EmptyState
              kind="first-use"
              headingLevel={3}
              headline={t('rules.sets.emptyTitle')}
              description={t('rules.sets.emptyBody')}
            />
          ) : (
            <SimpleTable<RuleSetVersionSummary>
              aria-label={t('rules.sets.table')}
              columns={columns}
              data={items}
              getRowId={(v) => `${v.ruleSetCode}@${v.version}`}
              onOpen={(v) => {
                void navigate(ruleSetPath(v.ruleSetCode, v.version));
              }}
            />
          )
        }
      </QueryView>
      {creating ? (
        <NewRuleSetDialog
          onClose={() => {
            setCreating(false);
          }}
        />
      ) : null}
    </Section>
  );
}

/** BO-UW-15: the rule-set list with status, and the issue-type catalogue, one tab each. */
export function RuleSetListPage() {
  const { t } = useTranslation('underwriting');
  const [tab, setTab] = useTabSearchParam('tab', 'sets');
  const items: TabItem[] = [
    { id: 'sets', label: t('rules.tabs.sets') },
    { id: 'issueTypes', label: t('rules.tabs.issueTypes') },
  ];
  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('rules.title')}
        description={t('rules.subtitle')}
      />
      <Tabs
        items={items}
        aria-label={t('rules.tabs.label')}
        selectedKey={tab ?? 'sets'}
        onSelectionChange={setTab}
      >
        {(item) => (item.id === 'issueTypes' ? <IssueTypesTab /> : <RuleSetsTab />)}
      </Tabs>
    </div>
  );
}
