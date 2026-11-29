import { useTranslation } from 'react-i18next';

import { Banner } from '../../../design-system';

/**
 * Open user decision (release windows): the activation date and the sales windows are set when the release is
 * scheduled and are not part of the approval, so a checker approves the content only. Shown plainly, not changed.
 */
export function WindowsNotice() {
  const { t } = useTranslation('products');
  return (
    <Banner variant="info" title={t('release.windows.title')}>
      {t('release.windows.body')}
    </Banner>
  );
}
