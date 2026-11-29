import type { RouteObject } from 'react-router';

import { RequireRole } from '../../auth/RequireRole';
import { aiAdminRoles, approvalRoles, auditRoles } from '../../auth/roles';
import type { ModuleRoutes } from '../../app-shell/moduleRegistry';

const routes: RouteObject[] = [
  {
    // Settings home (BO-PLT-12): tiles only for the admin screens the user's roles can open, so no guard here.
    path: 'admin',
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('./admin/AdminHomePage')).AdminHomePage,
        }),
      },
    ],
  },
  {
    // AI control plane (SL6-UI-PLT-AI): AI administrators only.
    path: 'admin/ai',
    element: <RequireRole roles={aiAdminRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../platform/ai/AiControlPage')).AiControlPage,
        }),
      },
    ],
  },
  {
    // Audit trail viewer (BO-PLT-13): administrators and compliance officers.
    path: 'admin/audit',
    element: <RequireRole roles={auditRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('./audit/AuditPage')).AuditPage,
        }),
      },
    ],
  },
  {
    // Approvals inbox (BO-PLT-14): maker-checker decisions for the caller's roles.
    path: 'admin/approvals',
    element: <RequireRole roles={approvalRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('./approvals/ApprovalsPage')).ApprovalsPage,
        }),
      },
      {
        path: ':id',
        lazy: async () => ({
          Component: (await import('./approvals/ApprovalDetailPage')).ApprovalDetailPage,
        }),
      },
    ],
  },
];

export default {
  order: 170,
  routes,
  implemented: ['/admin'],
} satisfies ModuleRoutes;
