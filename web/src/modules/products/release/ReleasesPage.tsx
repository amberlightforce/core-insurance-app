import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';

import { Tabs, useTabSearchParam, type TabItem } from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader } from '../../staff/PageHeader';
import styles from '../../staff/staff.module.css';
import { FallbackTab } from './FallbackTab';
import { ReviewQueue } from './ReviewQueue';
import { Workbench } from './Workbench';

/** BO-PFC-12: review, release and fall-back of product versions. */
export function ReleasesPage() {
  const { t } = useTranslation('products');
  const [tab, setTab] = useTabSearchParam('tab', 'review');
  const items = useMemo<TabItem[]>(
    () => [
      { id: 'review', label: t('release.tabs.review') },
      { id: 'release', label: t('release.tabs.release') },
      { id: 'fallback', label: t('release.tabs.fallback') },
    ],
    [t],
  );
  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('release.title')}
        description={t('release.subtitle')}
        actions={
          <LinkButton variant="secondary" to="/products">
            {t('back')}
          </LinkButton>
        }
      />
      <Tabs
        aria-label={t('release.tabs.label')}
        items={items}
        {...(tab ? { selectedKey: tab } : {})}
        onSelectionChange={setTab}
      >
        {(item) =>
          item.id === 'release' ? (
            <Workbench />
          ) : item.id === 'fallback' ? (
            <FallbackTab />
          ) : (
            <ReviewQueue />
          )
        }
      </Tabs>
    </div>
  );
}
