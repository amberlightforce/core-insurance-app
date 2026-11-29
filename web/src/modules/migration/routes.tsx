import type { RouteObject } from 'react-router';

import { RequireRole } from '../../auth/RequireRole';
import {
  migrationDataRoles,
  migrationRoles,
  migrationSignoffRoles,
  migrationWaveRoles,
} from '../../auth/roles';
import type { ModuleRoutes } from '../../app-shell/moduleRegistry';

const routes: RouteObject[] = [
  {
    path: 'admin/migration',
    element: <RequireRole roles={migrationRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../migration/MigrationHomePage')).MigrationHomePage,
        }),
      },
      {
        path: 'batches/:batchId',
        lazy: async () => ({
          Component: (await import('../migration/BatchPage')).BatchPage,
        }),
      },
    ],
  },
  {
    path: 'admin/migration/waves',
    element: <RequireRole roles={migrationWaveRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../migration/waves/WavesPage')).WavesPage,
        }),
      },
      {
        path: ':waveId',
        lazy: async () => ({
          Component: (await import('../migration/waves/WavePage')).WavePage,
        }),
      },
    ],
  },
  {
    path: 'admin/migration/quality',
    element: <RequireRole roles={migrationDataRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../migration/quality/QualityPage')).QualityPage,
        }),
      },
    ],
  },
  {
    path: 'admin/migration/mapping',
    element: <RequireRole roles={migrationDataRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../migration/quality/MappingPage')).MappingPage,
        }),
      },
    ],
  },
  {
    path: 'admin/migration/reconciliation',
    element: <RequireRole roles={migrationSignoffRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../migration/reconciliation/ReconciliationPage'))
            .ReconciliationPage,
        }),
      },
    ],
  },
  {
    path: 'admin/migration/signoff',
    element: <RequireRole roles={migrationSignoffRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../migration/reconciliation/SignoffPage')).SignoffPage,
        }),
      },
    ],
  },
  {
    path: 'admin/migration/cutover',
    element: <RequireRole roles={migrationSignoffRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../migration/cutover/CutoverHomePage')).CutoverHomePage,
        }),
      },
      {
        path: ':planId',
        lazy: async () => ({
          Component: (await import('../migration/cutover/CutoverPage')).CutoverPage,
        }),
      },
    ],
  },
];

export default {
  order: 160,
  routes,
  implemented: [
    '/admin/migration',
    '/admin/migration/waves',
    '/admin/migration/quality',
    '/admin/migration/mapping',
    '/admin/migration/reconciliation',
    '/admin/migration/signoff',
    '/admin/migration/cutover',
  ],
} satisfies ModuleRoutes;
