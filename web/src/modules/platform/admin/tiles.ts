import { visibleNavItems, type NavItem } from '../../../app-shell/navigation';

/** Every settings screen a module registered in the rail under `/admin/…`, limited to what the roles may open. */
export function adminTiles(items: NavItem[], roles: readonly string[]): NavItem[] {
  return visibleNavItems(items, roles).filter((item) => item.to.startsWith('/admin/'));
}
