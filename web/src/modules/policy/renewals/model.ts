import type { RenewalItemOutcome } from './api';

/** Outcomes in the order the counters are shown. */
export const outcomes: RenewalItemOutcome[] = [
  'PENDING',
  'CREATED',
  'WOULD_CREATE',
  'SKIPPED_NON_RENEWED',
  'SKIPPED_VULNERABLE',
  'SKIPPED_EXISTING',
  'FAILED',
];

/** Items handled so far: everything except PENDING. */
export function handled(counts: Record<string, number>, total: number): number {
  return Math.max(0, total - (counts.PENDING ?? 0));
}
