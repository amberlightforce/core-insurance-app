import type { MatrixEntry, MatrixLevel, MatrixOutcome, MatrixVersion, ScenarioInput } from './api';
import { readSession } from '../../../dev-auth/devAuth';

/** Dimension values of the matrix (the server's MatrixDims); `*` is the wildcard. */
export const wildcard = '*';
export const outcomes: MatrixOutcome[] = ['ALLOW', 'REFER', 'DENY'];
export const channelCodes = ['WEB_DIRECT', 'AGENCY', 'STAFF', 'API', 'AI_CHN'] as const;
export const actorTypes = ['CUSTOMER', 'AGENT', 'STAFF', 'PARTNER', 'AI_AGENT'] as const;
export const transactionTypes = [
  'policy.change',
  'policy.renewal.accept',
  'policy.renewal.decline',
  'policy.cancel',
  'policy.bind',
  'contact.update',
  'withdrawal.declare',
  'claim.notify',
  'payment.pay',
  'document.download',
  'quote.start',
] as const;

/** The identity of an entry inside a matrix (same shape as the server's `MatrixEntry.Key`). */
export const entryKey = (
  e: Pick<MatrixEntry, 'transactionType' | 'channel' | 'actorType' | 'productLine'>,
) => `${e.transactionType}|${e.channel}|${e.actorType}|${e.productLine}`;

/** EU and country entries are final: the server refuses any change (CHN-ERR-FINAL-ENTRY). */
export const isFinal = (level: MatrixLevel) => level === 'EU' || level === 'COUNTRY';

/** Specificity (REQ-CHN-049): the more precise an entry, the sooner it wins. Used only to order the grid. */
export function specificity(e: MatrixEntry): number {
  return (
    (e.transactionType !== wildcard ? 8 : 0) +
    (e.actorType !== wildcard ? 4 : 0) +
    (e.channel !== wildcard ? 2 : 0) +
    (e.productLine !== wildcard ? 1 : 0)
  );
}

/** Whether an actor key from the API (`USER:dev:underwriter`) and the signed-in session are the same person. */
export function isSamePerson(actor: string | null | undefined): boolean {
  const user = readSession()?.user;
  if (!user || !actor) return false;
  const ids = [user.id];
  if (user.actorKey) ids.push(user.actorKey, user.actorKey.replace(/^USER:/, ''));
  const bare = actor.replace(/^USER:/, '');
  return ids.includes(actor) || ids.includes(bare);
}

/** Whether the signed-in person prepared this version: this only hides controls, the server enforces separation of duties. */
export function iPrepared(v: MatrixVersion): boolean {
  return isSamePerson(v.createdBy) || isSamePerson(v.submittedBy);
}

export interface ScenarioForm {
  name: string;
  transactionType: string;
  channel: string;
  actorType: string;
  productLine: string;
  amount: string;
  expect: MatrixOutcome | '';
}

export const emptyScenario: ScenarioForm = {
  name: '',
  transactionType: '',
  channel: '',
  actorType: '',
  productLine: '',
  amount: '',
  expect: '',
};

/** The scenario body the server reads; blank optional parts are left out. */
export function toScenarioInput(form: ScenarioForm, expect: MatrixOutcome): ScenarioInput {
  return {
    name: form.name.trim(),
    transactionType: form.transactionType,
    channel: form.channel,
    actorType: form.actorType,
    ...(form.productLine.trim() ? { productLine: form.productLine.trim() } : {}),
    ...(form.amount.trim() ? { amount: form.amount.trim() } : {}),
    expect,
  };
}

/** A non-negative decimal as the server reads it (dot, no grouping). */
export const isAmount = (text: string) => /^\d{1,12}(\.\d{1,2})?$/.test(text.trim());
