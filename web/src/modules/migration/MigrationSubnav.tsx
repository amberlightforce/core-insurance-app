import { useTranslation } from 'react-i18next';

import { LinkButton } from '../staff/LinkButton';
import styles from './Migration.module.css';

const links = [
  { id: 'batches', to: '/admin/migration' },
  { id: 'waves', to: '/admin/migration/waves' },
  { id: 'quality', to: '/admin/migration/quality' },
  { id: 'mapping', to: '/admin/migration/mapping' },
] as const;

/** Links between the migration areas (the nav rail has one entry for the whole module). */
export function MigrationSubnav({ current }: { current: (typeof links)[number]['id'] }) {
  const { t } = useTranslation('migration');
  return (
    <nav className={styles.subnav} aria-label={t('subnav.label')}>
      {links.map((l) => (
        <LinkButton key={l.id} to={l.to} variant={l.id === current ? 'secondary' : 'link'}>
          {t(`subnav.${l.id}`)}
        </LinkButton>
      ))}
    </nav>
  );
}
