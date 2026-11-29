import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Button, Select, TextField } from '../../../design-system';
import { UwActionDialog } from '../workbench/UwActionDialog';
import {
  useIssueTypes,
  type RuleSetDefinition,
  type RuleSetEditPatch,
  type RuleSetRule,
} from './api';
import local from './rules.module.css';

/** Cell edits not yet saved, keyed by rule id and column name. */
export type DirtyCells = Record<string, string>;

export const cellKey = (ruleId: string, column: string) => `${ruleId}\u0000${column}`;

/** The message columns hold a quoted literal; the editor shows and takes the plain text. */
const textColumns = new Set(['messageEn', 'messageEl']);

export function showValue(column: string, raw: string): string {
  if (textColumns.has(column) && raw.length >= 2 && raw.startsWith('"') && raw.endsWith('"')) {
    return raw.slice(1, -1);
  }
  return raw;
}

export function storeValue(column: string, shown: string): string {
  return textColumns.has(column) ? `"${shown}"` : shown;
}

/** Patches for the dirty cells that differ from the stored value. */
export function patchesOf(definition: RuleSetDefinition, dirty: DirtyCells): RuleSetEditPatch[] {
  const patches: RuleSetEditPatch[] = [];
  for (const rule of definition.rules) {
    const columns = [
      ...definition.inputs.map((c, i) => ({ name: c.name, stored: rule.conditions[i] ?? '' })),
      ...definition.outputs.map((c, i) => ({ name: c.name, stored: rule.outputs[i] ?? '' })),
    ];
    for (const column of columns) {
      const shown = dirty[cellKey(rule.id, column.name)];
      if (shown === undefined) continue;
      const value = storeValue(column.name, shown);
      if (value !== column.stored) {
        patches.push({ op: 'SET_CELL', ruleId: rule.id, column: column.name, value });
      }
    }
  }
  return patches;
}

export interface DecisionTableProps {
  definition: RuleSetDefinition;
  editable: boolean;
  dirty: DirtyCells;
  onCell: (ruleId: string, column: string, shown: string) => void;
  onRemove: (ruleId: string) => void;
}

function Cell(props: {
  rule: RuleSetRule;
  column: string;
  isOutput?: boolean;
  stored: string;
  editable: boolean;
  dirty: DirtyCells;
  onCell: DecisionTableProps['onCell'];
}) {
  const { t } = useTranslation('underwriting');
  const key = cellKey(props.rule.id, props.column);
  const shown = props.dirty[key] ?? showValue(props.column, props.stored);
  if (!props.editable) {
    return (
      <td>
        <span className={local.readValue} title={shown}>
          {shown}
        </span>
      </td>
    );
  }
  return (
    <td>
      <input
        className={local.cell}
        data-wide={textColumns.has(props.column) ? 'true' : props.isOutput ? 'mid' : undefined}
        data-dirty={props.dirty[key] !== undefined || undefined}
        aria-label={t('rules.table.cell', { rule: props.rule.id, column: props.column })}
        value={shown}
        spellCheck={false}
        onChange={(event) => {
          props.onCell(props.rule.id, props.column, event.target.value);
        }}
      />
    </td>
  );
}

/** The decision table: rows are rules, columns are the conditions (inputs) then the outputs; every rule needs a test case. */
export function DecisionTable(props: DecisionTableProps) {
  const { t } = useTranslation('underwriting');
  const { definition } = props;
  return (
    <div className={local.scroll} role="region" aria-label={t('rules.table.label')} tabIndex={0}>
      <table className={local.grid}>
        <thead>
          <tr>
            <th className={local.stickyCol} rowSpan={2} scope="col">
              {t('rules.table.rule')}
            </th>
            <th className={local.groupHead} colSpan={definition.inputs.length} scope="colgroup">
              {t('rules.table.conditions')}
            </th>
            <th className={local.groupHead} colSpan={definition.outputs.length} scope="colgroup">
              {t('rules.table.outputs')}
            </th>
            {props.editable ? <th rowSpan={2} scope="col" /> : null}
          </tr>
          <tr>
            {definition.inputs.map((column) => (
              <th key={`i-${column.name}`} scope="col" title={column.expression}>
                {column.name}
              </th>
            ))}
            {definition.outputs.map((column) => (
              <th key={`o-${column.name}`} scope="col">
                {column.name}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {definition.rules.map((rule) => (
            <tr key={rule.id}>
              <th className={`${local.stickyCol} ${local.ruleId}`} scope="row">
                {rule.id}
              </th>
              {definition.inputs.map((column, index) => (
                <Cell
                  key={`i-${column.name}`}
                  rule={rule}
                  column={column.name}
                  stored={rule.conditions[index] ?? ''}
                  editable={props.editable}
                  dirty={props.dirty}
                  onCell={props.onCell}
                />
              ))}
              {definition.outputs.map((column, index) => (
                <Cell
                  key={`o-${column.name}`}
                  rule={rule}
                  column={column.name}
                  isOutput
                  stored={rule.outputs[index] ?? ''}
                  editable={props.editable}
                  dirty={props.dirty}
                  onCell={props.onCell}
                />
              ))}
              {props.editable ? (
                <td>
                  <Button
                    variant="danger-ghost"
                    size="sm"
                    onPress={() => {
                      props.onRemove(rule.id);
                    }}
                    aria-label={t('rules.table.remove', { rule: rule.id })}
                  >
                    {t('rules.table.removeShort')}
                  </Button>
                </td>
              ) : null}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

export interface AddRuleDialogProps {
  definition: RuleSetDefinition;
  isBusy: boolean;
  error: unknown;
  onAdd: (rule: RuleSetRule) => void;
  onClose: () => void;
}

/** A new rule: a unique id and the issue type it raises (severity and blocking point come from the catalogue). */
export function AddRuleDialog(props: AddRuleDialogProps) {
  const { t, i18n } = useTranslation('underwriting');
  const issueTypes = useIssueTypes('', true);
  const [id, setId] = useState('');
  const [issueType, setIssueType] = useState<string | null>(null);
  const [tried, setTried] = useState(false);
  const idTaken = props.definition.rules.some((rule) => rule.id === id.trim());
  const idInvalid = !/^[A-Za-z0-9][A-Za-z0-9_-]{1,63}$/.test(id.trim()) || idTaken;
  const el = i18n.language.startsWith('el');
  const submit = () => {
    setTried(true);
    const chosen = issueTypes.data?.find((item) => item.code === issueType);
    if (idInvalid || !chosen) return;
    const values: Record<string, string> = {
      ruleType: `"${chosen.severity}"`,
      issueType: `"${chosen.code}"`,
      severity: `"${chosen.severity}"`,
      blockingPoint: `"${chosen.blockingPoint}"`,
      messageEn: `"${chosen.nameEn}"`,
      messageEl: `"${chosen.nameEl}"`,
    };
    props.onAdd({
      id: id.trim(),
      conditions: props.definition.inputs.map(() => '-'),
      outputs: props.definition.outputs.map((column) => values[column.name] ?? '""'),
    });
  };
  return (
    <UwActionDialog
      title={t('rules.addRule.title')}
      lead={t('rules.addRule.lead')}
      submitLabel={t('rules.addRule.submit')}
      failedTitle={t('rules.addRule.failed')}
      isBusy={props.isBusy}
      error={props.error}
      onSubmit={submit}
      onClose={props.onClose}
    >
      <TextField
        label={t('rules.addRule.id')}
        isRequired
        autoFocus
        value={id}
        onChange={setId}
        errorMessage={
          tried && idInvalid
            ? t(idTaken ? 'rules.addRule.idTaken' : 'rules.addRule.idInvalid')
            : undefined
        }
      />
      <Select
        label={t('rules.addRule.issueType')}
        isRequired
        value={issueType}
        onChange={setIssueType}
        isLoading={issueTypes.isPending}
        options={(issueTypes.data ?? []).map((item) => ({
          id: item.code,
          label: el ? item.nameEl : item.nameEn,
          code: item.code,
        }))}
        errorMessage={
          tried && issueType === null ? t('rules.addRule.issueTypeRequired') : undefined
        }
      />
    </UwActionDialog>
  );
}
