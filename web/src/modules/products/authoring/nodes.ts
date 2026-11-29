import { getAt, pointer, type Json } from './pointer';

export type NodeKind = 'product' | 'element' | 'coverage' | 'chargeType';

export interface FieldSpec {
  /** i18n key under `authoring.field`. */
  id: string;
  /** Path below the node. */
  path: string[];
  type: 'text' | 'number' | 'bool';
  /** An optional field may be removed by clearing it. */
  optional?: boolean;
}

export interface TreeNode {
  id: string;
  kind: NodeKind;
  /** JSON pointer of the node in the draft. */
  base: string;
  /** Path tokens of the node in the draft. */
  tokens: (string | number)[];
  code: string;
  name: { el: string; en: string } | null;
}

const names: FieldSpec[] = [
  { id: 'nameEl', path: ['name', 'el'], type: 'text' },
  { id: 'nameEn', path: ['name', 'en'], type: 'text' },
];

export const fieldSpecs: Record<NodeKind, FieldSpec[]> = {
  product: [
    ...names.map((f) => ({ ...f, path: ['product', ...f.path] })),
    { id: 'defaultTerm', path: ['terms', 'default'], type: 'text' },
    { id: 'dayCount', path: ['dayCount'], type: 'text' },
    { id: 'offeringRequired', path: ['offeringRequired'], type: 'bool' },
  ],
  element: [
    ...names,
    { id: 'parent', path: ['parent'], type: 'text', optional: true },
    { id: 'minimum', path: ['minimum'], type: 'number' },
    { id: 'maximum', path: ['maximum'], type: 'number' },
  ],
  coverage: [
    ...names,
    { id: 'existence', path: ['existence'], type: 'text' },
    { id: 'removal', path: ['removal'], type: 'text' },
    { id: 'coveredElement', path: ['coveredElement'], type: 'text' },
  ],
  chargeType: [
    ...names,
    { id: 'category', path: ['category'], type: 'text' },
    { id: 'handling', path: ['handling'], type: 'text' },
    { id: 'taxClass', path: ['taxClass'], type: 'text', optional: true },
    { id: 'glKey', path: ['glKey'], type: 'text', optional: true },
    { id: 'writtenPremium', path: ['writtenPremium'], type: 'bool' },
    { id: 'commissionable', path: ['commissionable'], type: 'bool' },
    { id: 'riCedable', path: ['riCedable'], type: 'bool' },
  ],
};

const lists = [
  ['elements', 'element'],
  ['coverages', 'coverage'],
  ['chargeTypes', 'chargeType'],
] as const;

export type Group = (typeof lists)[number][0];

export const productNode: TreeNode = {
  id: 'product',
  kind: 'product',
  base: '',
  tokens: [],
  code: 'product',
  name: null,
};

/** The editable nodes of a draft: the product header, then its elements, coverages and charge types. */
export function treeOf(draft: Json): Record<Group, TreeNode[]> {
  const out = { elements: [], coverages: [], chargeTypes: [] } as Record<Group, TreeNode[]>;
  for (const [group, kind] of lists) {
    const items = getAt(draft, [group]);
    if (!Array.isArray(items)) continue;
    items.forEach((item, index) => {
      const o = item as { code?: string; name?: { el: string; en: string } };
      out[group].push({
        id: `${kind}:${String(index)}`,
        kind,
        base: pointer(group, index),
        tokens: [group, index],
        code: o.code ?? String(index),
        name: o.name ?? null,
      });
    });
  }
  return out;
}

/** The node a finding or diff path points at: `elements[1].parent`, `/elements/2/parent` or `/elements[vehicle]/parent`. */
export function nodeForPath(tree: Record<Group, TreeNode[]>, path: string): TreeNode | null {
  const m = /^\/?(elements|coverages|chargeTypes)(?:\/(\d+)|\[([^\]]+)\])/.exec(path);
  if (!m) return null;
  const list = tree[m[1] as Group];
  const key = m[2] ?? m[3] ?? '';
  return /^\d+$/.test(key)
    ? (list[Number(key)] ?? null)
    : (list.find((n) => n.code === key) ?? null);
}

export function valueOf(draft: Json, node: TreeNode, field: FieldSpec): Json | undefined {
  return getAt(draft, [...node.tokens.map(String), ...field.path]);
}
