import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';

import { ageParts } from './api';

/** How long a request has waited, e.g. «3 d 4 h». */
export function ageText(t: TFunction, from: string): string {
  const { d, h, m } = ageParts(from);
  if (d > 0) return t('approvals.age.dh', { d, h });
  if (h > 0) return t('approvals.age.hm', { h, m });
  return t('approvals.age.m', { m });
}

/** The approval type code as a readable label when known, else the code itself. */
export function useTypeLabel(): (code: string) => string {
  const { t } = useTranslation('platform');
  return (code) => t(`approvals.types.${code.replaceAll('.', '_')}`, { defaultValue: code });
}
