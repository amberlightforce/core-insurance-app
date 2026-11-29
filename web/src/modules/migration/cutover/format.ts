/** Human duration of a step (the server stores milliseconds). */
export function formatDuration(ms: number | null | undefined): string {
  if (ms == null) return '—';
  if (ms < 1000) return `${String(ms)} ms`;
  const s = ms / 1000;
  return s < 60
    ? `${s.toFixed(1)} s`
    : `${String(Math.floor(s / 60))} min ${String(Math.round(s % 60))} s`;
}

/** Splits the pasted batch ids (one per line; commas or spaces also work). */
export function parseBatchIds(text: string): string[] {
  return text
    .split(/[\s,;]+/)
    .map((x) => x.trim())
    .filter(Boolean);
}
