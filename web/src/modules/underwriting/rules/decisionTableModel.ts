import type { RuleSetDefinition, RuleSetEditPatch } from './api';

/** Cell edits not yet saved, keyed by rule id and column name. */
export type DirtyCells = Record<string, string>;

export const cellKey = (ruleId: string, column: string) => `${ruleId}\u0000${column}`;

/** The message columns hold a quoted literal; the editor shows and takes the plain text. */
export const textColumns = new Set(['messageEn', 'messageEl']);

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
