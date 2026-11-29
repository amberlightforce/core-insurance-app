import type { TFunction } from 'i18next';

import type { ChangeSetFinding } from '../../../api/types';

/** A lint finding in the user's language: the localised text of its PFC-LINT code, else the server's own message. */
export function findingText(t: TFunction<'products'>, f: ChangeSetFinding): string {
  const key = `authoring.lint.${f.code}`;
  return t(key, { defaultValue: f.message });
}
