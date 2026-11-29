/** Mapping helpers of the rate-table import form. */
export interface Column {
  name: string;
  type: string;
  expression?: string;
}

/** «name:type:expression» per line (the expression is the rating input the column reads; outputs have none). */
export function parseColumns(text: string): Column[] {
  return text
    .split('\n')
    .map((line) => line.trim())
    .filter(Boolean)
    .map((line) => {
      const [name = '', type = 'string', ...rest] = line.split(':').map((p) => p.trim());
      const expression = rest.join(':');
      return { name, type, ...(expression ? { expression } : {}) };
    });
}

export function buildMapping(form: {
  code: string;
  version: string;
  effectiveFrom: string;
  hitPolicy: string;
  dataStatus: string;
  inputs: string;
  outputs: string;
}): Record<string, unknown> {
  return {
    code: form.code.trim(),
    ...(form.version.trim() ? { version: form.version.trim() } : {}),
    hitPolicy: form.hitPolicy,
    dataStatus: form.dataStatus,
    ...(form.effectiveFrom.trim() ? { effectiveFrom: form.effectiveFrom.trim() } : {}),
    inputs: parseColumns(form.inputs),
    outputs: parseColumns(form.outputs),
  };
}
