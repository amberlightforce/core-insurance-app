import type { RouteObject } from 'react-router';

import { RequireRole } from '../../auth/RequireRole';
import { ruleSetAuthorRoles, underwritingRoles } from '../../auth/roles';
import type { ModuleRoutes } from '../../app-shell/moduleRegistry';

const loadWorkbench = async () => ({
  Component: (await import('./workbench/WorkbenchPage')).WorkbenchPage,
});

const routes: RouteObject[] = [
  {
    // BO-UW-15: rule-set authoring and release, and the issue-type catalogue.
    path: 'underwriting/rules',
    element: <RequireRole roles={ruleSetAuthorRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('./rules/RuleSetListPage')).RuleSetListPage,
        }),
      },
      {
        path: ':code/:version',
        lazy: async () => ({
          Component: (await import('./rules/RuleSetPage')).RuleSetPage,
        }),
      },
    ],
  },
  {
    path: 'policies/referrals',
    element: <RequireRole roles={underwritingRoles} />,
    children: [{ index: true, lazy: loadWorkbench }],
  },
  {
    // The «Ανάληψη κινδύνου» rail entry opens the same referral workbench (SL5-UI-UW-WB).
    path: 'underwriting',
    element: <RequireRole roles={underwritingRoles} />,
    children: [{ index: true, lazy: loadWorkbench }],
  },
];

export default {
  order: 50,
  routes,
  implemented: ['/underwriting', '/underwriting/rules'],
} satisfies ModuleRoutes;
