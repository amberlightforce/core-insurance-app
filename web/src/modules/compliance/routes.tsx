import type { RouteObject } from 'react-router';

import { RequireRole } from '../../auth/RequireRole';
import { complianceRoles, fiscalRoles, dsarRoles } from '../../auth/roles';
import type { ModuleRoutes } from '../../app-shell/moduleRegistry';

const routes: RouteObject[] = [
  {
    // NX-UI-09: complaints and statutory clocks landing; DSARs hang off it.
    path: 'compliance',
    element: <RequireRole roles={complianceRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../compliance/home/ComplianceHomePage')).ComplianceHomePage,
        }),
      },
    ],
  },
  {
    // NX-UI-11: fiscal documents, reconciliation breaks and the AI-system register.
    path: 'compliance/fiscal',
    element: <RequireRole roles={fiscalRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../compliance/fiscal/FiscalListPage')).FiscalListPage,
        }),
      },
      {
        // BO-CMP-14: reconciliation breaks and the run (declared before ':id' so it wins).
        path: 'breaks',
        lazy: async () => ({
          Component: (await import('../compliance/fiscal/FiscalBreaksPage')).FiscalBreaksPage,
        }),
      },
      {
        path: ':id',
        lazy: async () => ({
          Component: (await import('../compliance/fiscal/FiscalDocumentPage')).FiscalDocumentPage,
        }),
      },
    ],
  },
  {
    // BO-CMP-14: annual returns (A1004) and ENFIA confirmations (BO-CMP-10).
    path: 'compliance/returns',
    element: <RequireRole roles={complianceRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../compliance/returns/ReturnsListPage')).ReturnsListPage,
        }),
      },
      {
        path: 'enfia',
        lazy: async () => ({
          Component: (await import('../compliance/returns/EnfiaPage')).EnfiaPage,
        }),
      },
      {
        path: ':id',
        lazy: async () => ({
          Component: (await import('../compliance/returns/ReturnPage')).ReturnPage,
        }),
      },
    ],
  },
  {
    // BO-CMP-14: regulatory submissions workbench (BO-CMP-09).
    path: 'compliance/submissions',
    element: <RequireRole roles={complianceRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../compliance/submissions/SubmissionsListPage'))
            .SubmissionsListPage,
        }),
      },
      {
        path: ':id',
        lazy: async () => ({
          Component: (await import('../compliance/submissions/SubmissionPage')).SubmissionPage,
        }),
      },
    ],
  },
  {
    // BO-CMP-01: complaints list; BO-CMP-02: the case page.
    path: 'compliance/complaints',
    element: <RequireRole roles={complianceRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../compliance/complaints/ComplaintListPage')).ComplaintListPage,
        }),
      },
      {
        path: ':id',
        lazy: async () => ({
          Component: (await import('../compliance/complaints/ComplaintCasePage')).ComplaintCasePage,
        }),
      },
    ],
  },
  {
    // BO-CMP-03: statutory clocks.
    path: 'compliance/clocks',
    element: <RequireRole roles={complianceRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../compliance/clocks/ClockListPage')).ClockListPage,
        }),
      },
    ],
  },
  {
    path: 'compliance/ai-systems',
    element: <RequireRole roles={complianceRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../compliance/ai/AiRegisterPage')).AiRegisterPage,
        }),
      },
    ],
  },
  {
    path: 'compliance/dsar',
    element: <RequireRole roles={dsarRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../compliance/dsar/DsarListPage')).DsarListPage,
        }),
      },
      {
        path: ':dsarId',
        lazy: async () => ({
          Component: (await import('../compliance/dsar/DsarCasePage')).DsarCasePage,
        }),
      },
    ],
  },
];

export default {
  order: 120,
  routes,
  implemented: [
    '/compliance',
    '/compliance/dsar',
    '/compliance/fiscal',
    '/compliance/fiscal/breaks',
    '/compliance/ai-systems',
    '/compliance/submissions',
    '/compliance/returns',
    '/compliance/returns/enfia',
    '/compliance/complaints',
    '/compliance/clocks',
  ],
} satisfies ModuleRoutes;
