import type { ExposureClockView } from './api';

/** What the clock means to the handler, derived from CMP's status and the deadline against «now». */
export type ClockState = 'running' | 'dueSoon' | 'paused' | 'met' | 'breached' | 'cancelled';

export const DUE_SOON_MS = 24 * 3_600_000;

/**
 * CMP owns the state; the UI only adds that a clock which CMP still shows as running, but whose deadline passed,
 * is already late (the breach event may not have arrived yet). A fail-closed reading: late is never shown as running.
 */
export function clockState(clock: Pick<ExposureClockView, 'status' | 'deadline'>, now: number) {
  const status = clock.status.toUpperCase();
  if (status === 'MET') return 'met' as const;
  if (status === 'CANCELLED') return 'cancelled' as const;
  if (status === 'BREACHED' || status === 'ELAPSED') return 'breached' as const;
  if (status === 'PAUSED') return 'paused' as const;
  if (clock.deadline && Date.parse(clock.deadline) <= now) return 'breached' as const;
  if (status === 'WARNED') return 'dueSoon' as const;
  if (clock.deadline && Date.parse(clock.deadline) - now <= DUE_SOON_MS) return 'dueSoon' as const;
  return 'running' as const;
}

/** Milliseconds to the deadline (negative once passed); null when the clock has none. */
export function remainingMs(deadline: string | null | undefined, now: number): number | null {
  return deadline ? Date.parse(deadline) - now : null;
}

/** Whole days, hours and minutes of an absolute duration. */
export function splitDuration(ms: number) {
  const total = Math.floor(Math.abs(ms) / 60_000);
  return {
    days: Math.floor(total / 1440),
    hours: Math.floor((total % 1440) / 60),
    minutes: total % 60,
  };
}

/** The legal status of a clock or look-back value that Production accepts (MKT: Settled, NotRegulatory). */
export function isConfirmedLegalStatus(status: string | null | undefined): boolean {
  const s = (status ?? '').toLowerCase();
  return s === 'settled' || s === 'notregulatory';
}
