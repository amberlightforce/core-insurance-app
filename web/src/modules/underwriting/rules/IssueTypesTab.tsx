import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Button,
  EmptyState,
  SearchField,
  Select,
  Switch,
  TextField,
  announce,
  booleanColumn,
  identifierColumn,
  textColumn,
  toast,
  type DataColumn,
} from '../../../design-system';
import { Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import { UwActionDialog } from '../workbench/UwActionDialog';
import { ruleSetKeys, upsertIssueType, useIssueTypes, type IssueTypeItem } from './api';
import local from './rules.module.css';

const severities = ['REFER', 'DECLINE'] as const;
const lanes = ['STRAIGHT_THROUGH', 'ASSISTED', 'EXPERT'] as const;
const blockingPoints = ['PRE_QUOTE', 'PRE_BIND', 'PRE_ISSUE', 'NON_BLOCKING'] as const;

function pick<T extends string>(options: readonly T[], value: string | null, fallback: T): T {
  return options.find((option) => option === value) ?? fallback;
}

function IssueTypeDialog({
  existing,
  onClose,
}: {
  existing: IssueTypeItem | null;
  onClose: () => void;
}) {
  const { t } = useTranslation('underwriting');
  const client = useQueryClient();
  const { keyFor, release } = useIdempotencyKey();
  const [code, setCode] = useState(existing?.code ?? '');
  const [nameEl, setNameEl] = useState(existing?.nameEl ?? '');
  const [nameEn, setNameEn] = useState(existing?.nameEn ?? '');
  const [severity, setSeverity] = useState<(typeof severities)[number]>(
    existing?.severity ?? 'REFER',
  );
  const [lane, setLane] = useState<(typeof lanes)[number]>(existing?.defaultLane ?? 'ASSISTED');
  const [blocking, setBlocking] = useState<(typeof blockingPoints)[number]>(
    existing?.blockingPoint ?? 'PRE_BIND',
  );
  const [active, setActive] = useState(existing?.active ?? true);
  const [tried, setTried] = useState(false);
  const mutation = useMutation({
    mutationFn: (body: Parameters<typeof upsertIssueType>[0]) =>
      upsertIssueType(body, keyFor(body)),
    onSuccess: async () => {
      release();
      await client.invalidateQueries({ queryKey: ruleSetKeys.issueTypes });
      announce(t('rules.issueTypes.done'));
      toast.success({ title: t('rules.issueTypes.done') });
      onClose();
    },
  });
  const codeInvalid = !/^[A-Z0-9_]{2,64}$/.test(code.trim());
  const invalid = codeInvalid || nameEl.trim() === '' || nameEn.trim() === '';
  const submit = () => {
    setTried(true);
    if (invalid) return;
    mutation.mutate({
      code: code.trim(),
      nameEl: nameEl.trim(),
      nameEn: nameEn.trim(),
      severity,
      defaultLane: lane,
      blockingPoint: blocking,
      active,
      ...(existing ? { recordVersion: existing.recordVersion } : {}),
    });
  };
  return (
    <UwActionDialog
      title={
        existing
          ? t('rules.issueTypes.editTitle', { code: existing.code })
          : t('rules.issueTypes.newTitle')
      }
      lead={t('rules.issueTypes.lead')}
      submitLabel={t('rules.issueTypes.save')}
      failedTitle={t('rules.issueTypes.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={submit}
      onClose={onClose}
    >
      <TextField
        label={t('rules.issueTypes.code')}
        isRequired
        value={code}
        onChange={setCode}
        isDisabled={existing !== null}
        helperText={t('rules.issueTypes.codeHelp')}
        errorMessage={tried && codeInvalid ? t('rules.issueTypes.codeInvalid') : undefined}
      />
      <TextField
        label={t('rules.issueTypes.nameEn')}
        isRequired
        value={nameEn}
        onChange={setNameEn}
        errorMessage={
          tried && nameEn.trim() === '' ? t('rules.issueTypes.nameRequired') : undefined
        }
      />
      <TextField
        label={t('rules.issueTypes.nameEl')}
        isRequired
        value={nameEl}
        onChange={setNameEl}
        errorMessage={
          tried && nameEl.trim() === '' ? t('rules.issueTypes.nameRequired') : undefined
        }
      />
      <div className={local.formGrid}>
        <Select
          label={t('rules.issueTypes.severity')}
          value={severity}
          onChange={(v) => {
            setSeverity(pick(severities, v, 'REFER'));
          }}
          options={severities.map((id) => ({ id, label: t(`rules.severity.${id}`) }))}
        />
        <Select
          label={t('rules.issueTypes.lane')}
          value={lane}
          onChange={(v) => {
            setLane(pick(lanes, v, 'ASSISTED'));
          }}
          options={lanes.map((id) => ({ id, label: t(`rules.lane.${id}`) }))}
        />
        <Select
          label={t('rules.issueTypes.blocking')}
          value={blocking}
          onChange={(v) => {
            setBlocking(pick(blockingPoints, v, 'PRE_BIND'));
          }}
          options={blockingPoints.map((id) => ({ id, label: t(`rules.blocking.${id}`) }))}
        />
      </div>
      <Switch isSelected={active} onChange={setActive}>
        {t('rules.issueTypes.active')}
      </Switch>
    </UwActionDialog>
  );
}

/** The issue-type catalogue (uw.IssueType.search / upsert): code, names, severity, default lane, blocking point. */
export function IssueTypesTab() {
  const { t, i18n } = useTranslation('underwriting');
  const [text, setText] = useState('');
  const [activeOnly, setActiveOnly] = useState(false);
  const [editing, setEditing] = useState<IssueTypeItem | 'new' | null>(null);
  const query = useIssueTypes(text.trim(), activeOnly);
  const el = i18n.language.startsWith('el');
  const columns = useMemo<DataColumn<IssueTypeItem>[]>(
    () => [
      identifierColumn<IssueTypeItem>('code', t('rules.issueTypes.code'), (i) => i.code, {
        size: 200,
      }),
      textColumn<IssueTypeItem>('name', t('rules.issueTypes.name'), (i) =>
        el ? i.nameEl : i.nameEn,
      ),
      textColumn<IssueTypeItem>('severity', t('rules.issueTypes.severity'), (i) =>
        t(`rules.severity.${i.severity}`),
      ),
      textColumn<IssueTypeItem>('lane', t('rules.issueTypes.lane'), (i) =>
        t(`rules.lane.${i.defaultLane}`),
      ),
      textColumn<IssueTypeItem>('blocking', t('rules.issueTypes.blocking'), (i) =>
        t(`rules.blocking.${i.blockingPoint}`),
      ),
      booleanColumn<IssueTypeItem>('active', t('rules.issueTypes.active'), (i) => i.active),
    ],
    [t, el],
  );
  return (
    <Section
      family="ai"
      title={t('rules.issueTypes.title')}
      actions={
        <Button
          variant="primary"
          onPress={() => {
            setEditing('new');
          }}
        >
          {t('rules.issueTypes.new')}
        </Button>
      }
    >
      <div className={local.filters}>
        <div className={local.filterField}>
          <SearchField
            label={t('rules.filters.search')}
            value={text}
            onChange={setText}
            placeholder={t('rules.issueTypes.searchPlaceholder')}
          />
        </div>
        <Switch isSelected={activeOnly} onChange={setActiveOnly}>
          {t('rules.issueTypes.activeOnly')}
        </Switch>
      </div>
      <QueryView query={query}>
        {(items) =>
          items.length === 0 ? (
            <EmptyState
              kind="first-use"
              headingLevel={3}
              headline={t('rules.issueTypes.emptyTitle')}
              description={t('rules.issueTypes.emptyBody')}
            />
          ) : (
            <SimpleTable<IssueTypeItem>
              aria-label={t('rules.issueTypes.table')}
              columns={columns}
              data={items}
              getRowId={(i) => i.code}
              onOpen={(i) => {
                setEditing(i);
              }}
            />
          )
        }
      </QueryView>
      {editing !== null ? (
        <IssueTypeDialog
          existing={editing === 'new' ? null : editing}
          onClose={() => {
            setEditing(null);
          }}
        />
      ) : null}
    </Section>
  );
}
