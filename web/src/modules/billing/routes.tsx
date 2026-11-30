import type { RouteObject } from 'react-router';

import { RequireRole } from '../../auth/RequireRole';
import { billingRoles } from '../../auth/roles';
import { agencyViewRoles } from './agency/roles';
import type { ModuleRoutes } from '../../app-shell/moduleRegistry';

const routes: RouteObject[] = [
  {
    path: 'billing',
    lazy: async () => ({
      Component: (await import('../billing/BillingHomePage')).BillingHomePage,
    }),
  },
  {
    path: 'billing/accounts/:accountId',
    lazy: async () => ({ Component: (await import('../billing/AccountPage')).AccountPage }),
  },
  {
    path: 'billing/invoices/:invoiceId',
    lazy: async () => ({ Component: (await import('../billing/InvoicePage')).InvoicePage }),
  },
  {
    // SL4-UI-BIL: receivables and FS_CLEARING release approvals (billing roles; the guard is shared with refunds).
    path: 'billing/receivables',
    element: <RequireRole roles={billingRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../billing/receivables/ReceivablesListPage'))
            .ReceivablesListPage,
        }),
      },
      {
        path: ':receivableId',
        lazy: async () => ({
          Component: (await import('../billing/receivables/ReceivableDetailPage'))
            .ReceivableDetailPage,
        }),
      },
    ],
  },
  // NX-UI-14c: billing operations screens (billing roles).
  {
    path: 'billing/suspense',
    element: <RequireRole roles={[...billingRoles, 'Platform.Admin']} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../billing/ops/SuspensePage')).SuspensePage,
        }),
      },
      {
        path: ':suspenseItemId',
        lazy: async () => ({
          Component: (await import('../billing/ops/SuspensePage')).SuspensePage,
        }),
      },
    ],
  },
  {
    path: 'billing/plans',
    element: <RequireRole roles={billingRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../billing/ops/PlansPage')).PlansPage,
        }),
      },
    ],
  },
  {
    path: 'billing/mandates',
    element: <RequireRole roles={billingRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../billing/ops/MandatesPage')).MandatesPage,
        }),
      },
      {
        path: 'new',
        lazy: async () => ({
          Component: (await import('../billing/ops/NewMandatePage')).NewMandatePage,
        }),
      },
      {
        path: ':mandateId',
        lazy: async () => ({
          Component: (await import('../billing/ops/MandateDetailPage')).MandateDetailPage,
        }),
      },
    ],
  },
  {
    // BO-BIL-21: intermediary statements and commission (billing staff, finance and the platform admin read).
    path: 'billing/account-currents',
    element: <RequireRole roles={agencyViewRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../billing/agency/AccountCurrentsPage')).AccountCurrentsPage,
        }),
      },
      {
        path: ':statementId',
        lazy: async () => ({
          Component: (await import('../billing/agency/AccountCurrentDetailPage'))
            .AccountCurrentDetailPage,
        }),
      },
    ],
  },
  {
    path: 'billing/commission',
    element: <RequireRole roles={agencyViewRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../billing/agency/CommissionPage')).CommissionPage,
        }),
      },
    ],
  },
  {
    // SL6-UI-BIL-DELINQ: delinquency cases (billing roles; guard shared with refunds).
    path: 'billing/delinquency',
    element: <RequireRole roles={billingRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../billing/delinquency/DelinquencyListPage'))
            .DelinquencyListPage,
        }),
      },
      {
        path: ':delinquencyId',
        lazy: async () => ({
          Component: (await import('../billing/delinquency/DelinquencyDetailPage'))
            .DelinquencyDetailPage,
        }),
      },
    ],
  },
  {
    path: 'billing/releases',
    element: <RequireRole roles={billingRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../billing/receivables/ReleasesInboxPage')).ReleasesInboxPage,
        }),
      },
      {
        path: ':disbursementId',
        lazy: async () => ({
          Component: (await import('../billing/receivables/ReleaseDetailPage')).ReleaseDetailPage,
        }),
      },
    ],
  },
  {
    // Refund screens: billing roles see them, everyone else the no-permission state.
    path: 'billing/refunds',
    element: <RequireRole roles={billingRoles} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../billing/refunds/RefundsInboxPage')).RefundsInboxPage,
        }),
      },
      {
        path: ':refundId',
        lazy: async () => ({
          Component: (await import('../billing/refunds/RefundDetailPage')).RefundDetailPage,
        }),
      },
    ],
  },
  {
    // BO-BIL-22: bank statement reconciliation and the write-off inbox.
    path: 'billing/reconciliation',
    element: <RequireRole roles={[...billingRoles, 'Staff.Finance', 'Platform.Admin']} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../billing/reconciliation/ReconciliationPage'))
            .ReconciliationPage,
        }),
      },
    ],
  },
  {
    path: 'billing/write-offs',
    element: <RequireRole roles={[...billingRoles, 'Platform.Admin']} />,
    children: [
      {
        index: true,
        lazy: async () => ({
          Component: (await import('../billing/writeoffs/WriteOffsPage')).WriteOffsPage,
        }),
      },
    ],
  },
];

export default {
  order: 80,
  routes,
  implemented: [
    '/billing',
    '/billing/reconciliation',
    '/billing/write-offs',
    '/billing/account-currents',
    '/billing/commission',
  ],
} satisfies ModuleRoutes;
