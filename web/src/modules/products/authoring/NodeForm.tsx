import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import type { ChangeSetPatchOperation } from '../../../api/types';
import { Banner, Button, Switch, TextField } from '../../../design-system';
import styles from './authoring.module.css';
import { fieldSpecs, type TreeNode } from './nodes';
import { initial, invalid, operationsFor, type Draft } from './operations';
import type { Json } from './pointer';

export interface NodeFormProps {
  draft: Json;
  node: TreeNode;
  isReadOnly: boolean;
  isBusy: boolean;
  /** Findings whose path points at this node, shown above the fields. */
  findings: string[];
  onSave: (ops: ChangeSetPatchOperation[]) => void;
}

/** The form of one node: edits become JSON-pointer patch operations, saved together in one `edit` call. */
export function NodeForm({ draft, node, isReadOnly, isBusy, findings, onSave }: NodeFormProps) {
  const { t } = useTranslation('products');
  const start = initial(draft, node);
  const [values, setValues] = useState<Draft>(start);
  const [tried, setTried] = useState(false);
  const ops = operationsFor(draft, node, values);
  const set = (id: string, value: string | boolean) => {
    setValues((prev) => ({ ...prev, [id]: value }));
  };

  const save = () => {
    setTried(true);
    if (fieldSpecs[node.kind].some((f) => invalid(f, values[f.id] ?? '') !== null)) return;
    onSave(ops);
  };

  return (
    <div className={styles.form}>
      {findings.length > 0 ? (
        <Banner
          variant="warning"
          title={t('authoring.node.findingsHere', { count: findings.length })}
        >
          <ul>
            {findings.map((f) => (
              <li key={f}>{f}</li>
            ))}
          </ul>
        </Banner>
      ) : null}
      <div className={styles.fields}>
        {fieldSpecs[node.kind].map((f) => {
          const raw = values[f.id] ?? '';
          const problem = tried ? invalid(f, raw) : null;
          if (f.type === 'bool') {
            return (
              <Switch
                key={f.id}
                isSelected={raw === true}
                isReadOnly={isReadOnly}
                onChange={(on) => {
                  set(f.id, on);
                }}
              >
                {t(`authoring.field.${f.id}`)}
              </Switch>
            );
          }
          return (
            <TextField
              key={f.id}
              label={t(`authoring.field.${f.id}`)}
              value={String(raw)}
              isReadOnly={isReadOnly}
              inputMode={f.type === 'number' ? 'numeric' : 'text'}
              spellCheck={false}
              {...(f.optional ? { helperText: t('authoring.node.optional') } : {})}
              {...(problem ? { errorMessage: t(`authoring.node.${problem}`) } : {})}
              onChange={(v) => {
                set(f.id, v);
              }}
            />
          );
        })}
      </div>
      {isReadOnly ? null : (
        <div className={styles.actionRow}>
          <Button variant="primary" isDisabled={ops.length === 0} isLoading={isBusy} onPress={save}>
            {t('authoring.node.save', { count: ops.length })}
          </Button>
          <Button
            variant="secondary"
            isDisabled={ops.length === 0 || isBusy}
            onPress={() => {
              setValues(start);
              setTried(false);
            }}
          >
            {t('authoring.node.discard')}
          </Button>
        </div>
      )}
    </div>
  );
}
