import type { ModuleNav } from '../../app-shell/moduleRegistry';
import { intermediaryRoles } from '../../auth/roles';

export default {
  order: 35,
  items: [{ id: 'intermediaries', to: '/intermediaries', roles: intermediaryRoles }],
} satisfies ModuleNav;
