import type { RouteObject } from 'react-router';

import { RequireRole } from '../../auth/RequireRole';
import { aiAdminRoles } from '../../auth/roles';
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
];

export default {
  order: 170,
  routes,
  implemented: ['/admin'],
} satisfies ModuleRoutes;
