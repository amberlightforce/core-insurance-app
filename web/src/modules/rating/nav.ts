import { ratingRoles } from '../../auth/roles';
import type { ModuleNav } from '../../app-shell/moduleRegistry';

export default {
  order: 145,
  items: [{ id: 'rating', to: '/rating', roles: ratingRoles }],
} satisfies ModuleNav;
