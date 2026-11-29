import type { RouteObject } from 'react-router';

import type { ModuleRoutes } from '../../app-shell/moduleRegistry';
import { RequireRole } from '../../auth/RequireRole';
import { intermediaryRoles } from '../../auth/roles';

const routes: RouteObject[] = [
  {
    path: 'intermediaries',
    element: <RequireRole roles={intermediaryRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../intermediaries/IntermediariesPage')).IntermediariesPage,
        }),
      },
      {
        path: 'new',
        lazy: async () => ({
          Component: (await import('../intermediaries/IntermediaryCreatePage'))
            .IntermediaryCreatePage,
        }),
      },
      {
        path: ':intermediaryId',
        lazy: async () => ({
          Component: (await import('../intermediaries/IntermediaryViewPage')).IntermediaryViewPage,
        }),
      },
    ],
  },
];

export default {
  order: 35,
  routes,
  implemented: ['/intermediaries'],
} satisfies ModuleRoutes;
