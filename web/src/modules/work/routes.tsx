import type { RouteObject } from 'react-router';

import type { ModuleRoutes } from '../../app-shell/moduleRegistry';
import { inboundRoles, requestRoles } from '../../auth/roles';
import { RequireRole } from '../../auth/RequireRole';

const routes: RouteObject[] = [
  {
    // «My work»: the WRK task inbox plus the older per-module queues («Other queues»).
    path: 'work',
    lazy: async () => ({ Component: (await import('../work/WorkPage')).WorkPage }),
  },
  {
    path: 'work/inbound',
    element: <RequireRole roles={inboundRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../work/inbound/InboundPage')).InboundPage,
        }),
      },
    ],
  },
  {
    path: 'work/requests',
    element: <RequireRole roles={requestRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../work/requests/RequestsPage')).RequestsPage,
        }),
      },
    ],
  },
  {
    path: 'work/tasks/:activityId',
    lazy: async () => ({
      Component: (await import('../work/TaskDetailPage')).TaskDetailPage,
    }),
  },
];

export default {
  order: 20,
  routes,
  implemented: ['/work', '/work/inbound', '/work/requests'],
} satisfies ModuleRoutes;
