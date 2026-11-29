import type { ChangeSetPatchOperation } from '../../../api/types';
import { fieldSpecs, valueOf, type FieldSpec, type TreeNode } from './nodes';
import { pointer, type Json } from './pointer';

export type Draft = Record<string, string | boolean>;

const text = (v: Json | undefined) =>
  typeof v === 'string' ? v : typeof v === 'number' || typeof v === 'boolean' ? String(v) : '';

export function initial(draft: Json, node: TreeNode): Draft {
  const out: Draft = {};
  for (const f of fieldSpecs[node.kind]) {
    const v = valueOf(draft, node, f);
    out[f.id] = f.type === 'bool' ? v === true : text(v);
  }
  return out;
}

/** Patch operations that turn the current values of the node into the edited ones (replace, add, or remove). */
export function operationsFor(
  draft: Json,
  node: TreeNode,
  values: Draft,
): ChangeSetPatchOperation[] {
  const ops: ChangeSetPatchOperation[] = [];
  for (const f of fieldSpecs[node.kind]) {
    const current = valueOf(draft, node, f);
    const raw = values[f.id];
    const next: Json | undefined =
      f.type === 'bool'
        ? raw === true
        : f.type === 'number'
          ? Number(raw)
          : String(raw).trim() === ''
            ? undefined
            : String(raw).trim();
    if (JSON.stringify(current) === JSON.stringify(next)) continue;
    // A boolean that was absent and is switched off stays absent.
    if (f.type === 'bool' && current === undefined && next === false) continue;
    const path = pointer(...node.tokens, ...f.path);
    if (next === undefined) ops.push({ op: 'remove', path });
    else ops.push({ op: current === undefined ? 'add' : 'replace', path, value: next });
  }
  return ops;
}

export function invalid(f: FieldSpec, raw: string | boolean): 'required' | 'integer' | null {
  if (f.type === 'bool') return null;
  const s = String(raw).trim();
  if (f.type === 'number') return /^\d+$/.test(s) ? null : 'integer';
  return s === '' && !f.optional ? 'required' : null;
}
