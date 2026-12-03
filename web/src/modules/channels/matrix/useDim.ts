import { useTranslation } from 'react-i18next';

import { wildcard } from './model';

/** A dimension value for people: the wildcard reads «any», codes stay as they are. */
export function useDim() {
  const { t } = useTranslation('channels');
  return (kind: 'channel' | 'actor', value: string) =>
    value === wildcard ? t('matrix.any') : t(`matrix.${kind}.${value}`, { defaultValue: value });
}
