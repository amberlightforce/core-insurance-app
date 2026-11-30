import type { ModuleNav } from '../../app-shell/moduleRegistry';
import { inboundRoles, requestRoles } from '../../auth/roles';

export default {
  order: 20,
  items: [
    { id: 'work', to: '/work' },
    {
      id: 'work',
      to: '/work/inbound',
      label: 'inbound',
      icon: 'inboundDocuments',
      roles: inboundRoles,
    },
    {
      id: 'work',
      to: '/work/requests',
      label: 'requests',
      icon: 'workRequests',
      roles: requestRoles,
    },
  ],
} satisfies ModuleNav;
