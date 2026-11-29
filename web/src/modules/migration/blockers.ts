import type { TFunction } from 'i18next';

/** A sign-off blocker (NO_RUN, SIGNATORY_PENDING:FINANCE_CONTROLLER…) as a sentence. */
export function blockerText(t: TFunction<'migration'>, blocker: string): string {
  const [code = blocker, seat = ''] = blocker.split(':');
  return t(`signoff.blocker.${code}`, {
    defaultValue: blocker,
    role: t(`signoff.seat.${seat}`, { defaultValue: seat }),
  });
}
