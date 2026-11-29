/** Parses "AFM;ATAK[;policy]" lines (comma or semicolon) into import items; null when a line is malformed. */
export function parseImportLines(text: string) {
  const items = [];
  for (const raw of text.split('\n')) {
    const line = raw.trim();
    if (line === '') continue;
    const parts = line.split(/[;,]/).map((p) => p.trim());
    const [afm, property, policy] = parts;
    if (!afm || !property || parts.length > 3) return null;
    items.push({
      taxpayerAfm: afm,
      propertyId: property,
      ...(policy ? { declaredPolicyNumber: policy } : {}),
    });
  }
  return items;
}
