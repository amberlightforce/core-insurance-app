export const ruleSetPath = (code: string, version: string) =>
  `/underwriting/rules/${encodeURIComponent(code)}/${encodeURIComponent(version)}`;
