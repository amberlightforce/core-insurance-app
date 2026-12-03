import type { RouteObject } from 'react-router';

import { RequireRole } from '../../auth/RequireRole';
import { complianceRoles } from '../../auth/roles';
import type { ModuleRoutes } from '../../app-shell/moduleRegistry';

const routes: RouteObject[] = [
  {
    path: 'parties',
    lazy: async () => ({
      Component: (await import('../party/PartySearchPage')).PartySearchPage,
    }),
  },
  {
    path: 'parties/new',
    lazy: async () => ({
      Component: (await import('../party/PartyCreatePage')).PartyCreatePage,
    }),
  },
  {
    path: 'parties/screening',
    element: <RequireRole roles={complianceRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../party/screening/ScreeningQueuePage')).ScreeningQueuePage,
        }),
      },
    ],
  },
  {
    path: 'parties/:partyId/edit',
    lazy: async () => ({
      Component: (await import('../party/PartyEditPage')).PartyEditPage,
    }),
  },
  {
    path: 'parties/:partyId',
    lazy: async () => ({
      Component: (await import('../party/PartyViewPage')).PartyViewPage,
    }),
  },
];

export default {
  order: 30,
  routes,
  implemented: ['/parties'],
} satisfies ModuleRoutes;
