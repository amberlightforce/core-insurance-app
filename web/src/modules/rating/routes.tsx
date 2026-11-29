import type { RouteObject } from 'react-router';

import { RequireRole } from '../../auth/RequireRole';
import { ratingMakerRoles, ratingRoles } from '../../auth/roles';
import type { ModuleRoutes } from '../../app-shell/moduleRegistry';

const routes: RouteObject[] = [
  {
    // BO-RAT-14: rating artefacts, rate-table import and worksheets.
    path: 'rating',
    element: <RequireRole roles={ratingRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('./ArtefactListPage')).ArtefactListPage,
        }),
      },
      {
        path: 'artefacts/:hash',
        lazy: async () => ({
          Component: (await import('./ArtefactPage')).ArtefactPage,
        }),
      },
      {
        path: 'worksheets/:id',
        lazy: async () => ({
          Component: (await import('./WorksheetPage')).WorksheetPage,
        }),
      },
    ],
  },
  {
    path: 'rating/import',
    element: <RequireRole roles={ratingMakerRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('./ImportPage')).ImportPage,
        }),
      },
    ],
  },
];

export default {
  order: 145,
  routes,
  implemented: ['/rating', '/rating/import'],
} satisfies ModuleRoutes;
