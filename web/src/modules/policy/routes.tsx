import type { RouteObject } from 'react-router';

import { RequireRole } from '../../auth/RequireRole';
import { packRollbackReviewerRoles, renewalRoles } from '../../auth/roles';
import type { ModuleRoutes } from '../../app-shell/moduleRegistry';

const routes: RouteObject[] = [
  {
    path: 'policies',
    lazy: async () => ({
      Component: (await import('../policy/PoliciesHomePage')).PoliciesHomePage,
    }),
  },
  {
    path: 'policies/quotes',
    lazy: async () => ({
      Component: (await import('../quote/QuotesListPage')).QuotesListPage,
    }),
  },
  {
    path: 'policies/quotes/:jobId',
    lazy: async () => ({
      Component: (await import('../quote/QuoteJobPage')).QuoteJobPage,
    }),
  },
  {
    path: 'policies/quotes/new',
    lazy: async () => ({
      Component: (await import('../quote/QuoteWizardPage')).QuoteWizardPage,
    }),
  },
  {
    path: 'policies/renewals',
    element: <RequireRole roles={renewalRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../policy/renewals/RenewalRunsPage')).RenewalRunsPage,
        }),
      },
    ],
  },
  {
    path: 'policies/:policyId',
    lazy: async () => ({
      Component: (await import('../policy/PolicyViewPage')).PolicyViewPage,
    }),
  },
  {
    path: 'policies/:policyId/change',
    lazy: async () => ({
      Component: (await import('../policy/servicing/ChangeWorkspacePage')).ChangeWorkspacePage,
    }),
  },
  {
    path: 'policies/:policyId/cancel',
    lazy: async () => ({
      Component: (await import('../policy/servicing/CancellationPage')).CancellationPage,
    }),
  },
  {
    path: 'policies/:policyId/renew',
    lazy: async () => ({
      Component: (await import('../policy/servicing/RenewalPage')).RenewalPage,
    }),
  },
  {
    path: 'policies/:policyId/reinstate',
    lazy: async () => ({
      Component: (await import('../policy/servicing/ReinstatePage')).ReinstatePage,
    }),
  },
  {
    path: 'policies/:policyId/suspend',
    lazy: async () => ({
      Component: (await import('../policy/servicing/SuspensionPage')).SuspensionPage,
    }),
  },
  {
    path: 'policies/pack-rollback',
    element: <RequireRole roles={packRollbackReviewerRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../policy/packRollback/ExceptionQueuePage')).ExceptionQueuePage,
        }),
      },
      {
        path: ':exceptionId',
        lazy: async () => ({
          Component: (await import('../policy/packRollback/ExceptionDetailPage'))
            .ExceptionDetailPage,
        }),
      },
    ],
  },
];

export default {
  order: 40,
  routes,
  implemented: ['/policies', '/policies/quotes', '/policies/renewals', '/policies/pack-rollback'],
} satisfies ModuleRoutes;
