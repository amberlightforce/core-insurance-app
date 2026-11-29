export type QuoteAction = 'newVersion' | 'copy' | 'requote' | 'notTaken';

export const notTakenReasons = ['PRICE', 'COMPETITOR', 'NO_RESPONSE', 'COVER_CHANGED', 'OTHER'];

/** Which commands the job state allows (the API enforces them; the buttons only follow). */
export function allowedActions(state: string): QuoteAction[] {
  if (state === 'QUOTED') return ['newVersion', 'copy', 'requote', 'notTaken'];
  if (state === 'DRAFT') return ['copy', 'requote'];
  return ['copy'];
}
