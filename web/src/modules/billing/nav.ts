import { billingRoles } from '../../auth/roles';
import { agencyViewRoles } from './agency/roles';
import type { ModuleNav } from '../../app-shell/moduleRegistry';

export default {
  order: 80,
  items: [
    { id: 'billing', to: '/billing' },
    {
      id: 'billing',
      to: '/billing/reconciliation',
      label: 'bankReconciliation',
      icon: 'bankReconciliation',
      roles: billingRoles,
    },
    {
      id: 'billing',
      to: '/billing/write-offs',
      label: 'writeOffs',
      icon: 'writeOffs',
      roles: billingRoles,
    },
    {
      id: 'billing',
      to: '/billing/account-currents',
      label: 'accountCurrents',
      icon: 'accountCurrents',
      roles: agencyViewRoles,
    },
    {
      id: 'billing',
      to: '/billing/commission',
      label: 'commission',
      icon: 'commission',
      roles: agencyViewRoles,
    },
  ],
} satisfies ModuleNav;
