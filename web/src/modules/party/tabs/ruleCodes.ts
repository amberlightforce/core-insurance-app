const codePattern = /^[A-Z][A-Z0-9_]{0,63}$/;

/** Splits «A, B» into codes; null when one of them is not a valid code or there are more than 20. */
export function parseRuleCodes(text: string): string[] | null {
  const codes = text
    .split(/[\s,;]+/)
    .map((c) => c.trim().toUpperCase())
    .filter(Boolean);
  if (codes.length > 20 || codes.some((c) => !codePattern.test(c))) return null;
  return [...new Set(codes)];
}
