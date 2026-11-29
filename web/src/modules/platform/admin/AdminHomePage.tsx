import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';

import { aiAdminRoles, packRoles } from '../../../auth/roles';
import { useDevSession } from '../../../dev-auth/devAuth';
import { defaultNavItems, visibleNavItems, type NavItem } from '../../../app-shell/navigation';
import { Icon, moduleIcons, StatusPill } from '../../../design-system';
import { PageHeader, Section } from '../../staff/PageHeader';
import staff from '../../staff/staff.module.css';
import { useFeatureStates, knownFeatures } from '../ai/api';
import { usePacks } from '../../market/packs/api';
import styles from './AdminHome.module.css';

/** Every settings screen a module registered in the rail under `/admin/…`, limited to what the roles may open. */
export function adminTiles(items: NavItem[], roles: readonly string[]): NavItem[] {
  return visibleNavItems(items, roles).filter((item) => item.to.startsWith('/admin/'));
}

const holds = (roles: readonly string[], allowed: readonly string[]) =>
  roles.some((role) => allowed.includes(role));

function AiStatus() {
  const { t } = useTranslation('platform');
  const states = useFeatureStates(knownFeatures);
  const loaded = states.flatMap((s) => (s.data ? [s.data] : []));
  if (loaded.length === 0)
    return <span className={staff.muted}>{t('adminHome.status.unknown')}</span>;
  // TODO(hardening): the server has no read of the GLOBAL scope alone; it is inferred as on AiControlPage.
  const killed = loaded.every((s) => s.killSwitchActive);
  const on = loaded.filter((s) => s.allowed).length;
  return killed ? (
    <StatusPill
      semantic="breached"
      text={t('adminHome.status.aiStopped')}
      announceChanges={false}
    />
  ) : (
    <StatusPill
      semantic={on > 0 ? 'success' : 'warning'}
      text={t('adminHome.status.aiOn', { count: on })}
      announceChanges={false}
    />
  );
}

function PackStatus() {
  const { t } = useTranslation('platform');
  const packs = usePacks();
  if (!packs.data) return <span className={staff.muted}>{t('adminHome.status.unknown')}</span>;
  const active = packs.data.items.flatMap((p) =>
    p.activeVersions.map((v) => `${p.pack} ${v.version}`),
  );
  return (
    <span className={staff.muted}>
      {active.length > 0 ? active.join(' · ') : t('adminHome.status.noActivePack')}
    </span>
  );
}

/** SCR-PLT-ADMIN: the settings home: tiles to every admin screen the caller may open, plus a read-only status strip. */
export function AdminHomePage() {
  const { t } = useTranslation(['platform', 'shell']);
  const roles = useDevSession()?.user.roles ?? [];
  const tiles = adminTiles(defaultNavItems, roles);
  const showAi = holds(roles, aiAdminRoles);
  const showPacks = holds(roles, packRoles);
  // TODO(hardening): environment and dead-letter count join the strip once the shell exposes the environment
  // and PLT-04 offers a read the UI may call.
  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('platform:adminHome.overline')}
        title={t('platform:adminHome.title')}
        description={t('platform:adminHome.lead')}
      />
      {showAi || showPacks ? (
        <Section title={t('platform:adminHome.statusTitle')} family="teal">
          <dl className={styles.status}>
            {showPacks ? (
              <div>
                <dt>{t('platform:adminHome.status.packs')}</dt>
                <dd>
                  <PackStatus />
                </dd>
              </div>
            ) : null}
            {showAi ? (
              <div>
                <dt>{t('platform:adminHome.status.ai')}</dt>
                <dd>
                  <AiStatus />
                </dd>
              </div>
            ) : null}
          </dl>
        </Section>
      ) : null}
      <Section title={t('platform:adminHome.screens')} family="brand" count={tiles.length}>
        {tiles.length === 0 ? (
          <p className={staff.muted}>{t('platform:adminHome.none')}</p>
        ) : (
          <ul className={styles.tiles}>
            {tiles.map((item) => {
              const key = item.label ?? item.id;
              return (
                <li key={item.to}>
                  <Link to={item.to} className={styles.tile}>
                    <span className={styles.icon}>
                      <Icon icon={moduleIcons[item.icon ?? item.id]} size={20} />
                    </span>
                    <span className={styles.tileText}>
                      <span className={styles.tileTitle}>{t(`shell:nav.${key}`)}</span>
                      <span className={styles.tileBody}>
                        {t(`platform:adminHome.tiles.${key}`, { defaultValue: '' })}
                      </span>
                    </span>
                  </Link>
                </li>
              );
            })}
          </ul>
        )}
      </Section>
    </div>
  );
}
