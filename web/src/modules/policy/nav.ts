import { renewalRoles } from '../../auth/roles';
import type { ModuleNav } from '../../app-shell/moduleRegistry';

export default {
  order: 40,
  items: [
    { id: 'policies', to: '/policies' },
    { id: 'policies', to: '/policies/quotes', label: 'quotes', icon: 'quotes' },
    {
      id: 'policies',
      to: '/policies/renewals',
      label: 'renewals',
      icon: 'renewals',
      roles: renewalRoles,
    },
  ],
} satisfies ModuleNav;
