import { aiAdminRoles, approvalRoles, auditRoles } from '../../auth/roles';
import type { ModuleNav } from '../../app-shell/moduleRegistry';

export default {
  order: 170,
  items: [
    {
      id: 'admin',
      to: '/admin/ai',
      label: 'aiControl',
      icon: 'aiControl',
      roles: aiAdminRoles,
    },
    {
      id: 'admin',
      to: '/admin/approvals',
      label: 'approvals',
      icon: 'approvals',
      roles: approvalRoles,
    },
    {
      id: 'admin',
      to: '/admin/audit',
      label: 'audit',
      icon: 'audit',
      roles: auditRoles,
    },
  ],
} satisfies ModuleNav;
