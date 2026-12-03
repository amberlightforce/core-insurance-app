import { describe, expect, it } from 'vitest';

import { collectModules, type ModuleRoutes } from './moduleRegistry';
import { defaultNavItems } from './navigation';

describe('module registry', () => {
  it('orders discovered module files by their order number', () => {
    const modules = collectModules<ModuleRoutes>({
      '../modules/b/routes.tsx': { default: { order: 20, routes: [{ path: 'b' }] } },
      '../modules/fake/routes.tsx': { default: { order: 5, routes: [{ path: 'fake' }] } },
      '../modules/a/routes.tsx': { default: { order: 10, routes: [{ path: 'a' }] } },
    });
    expect(modules.flatMap((m) => m.routes.map((r) => r.path))).toEqual(['fake', 'a', 'b']);
  });

  it('discovers the real module nav files in the established rail order', () => {
    expect(defaultNavItems.map((item) => item.to)).toEqual([
      '/',
      '/work',
      '/work/inbound',
      '/work/requests',
      '/parties',
      '/intermediaries',
      '/policies',
      '/policies/quotes',
      '/policies/renewals',
      '/underwriting',
      '/underwriting/rules',
      '/policies/pack-rollback',
      '/channels/withdrawals',
      '/admin/permission-matrix',
      '/claims',
      '/claims/fs-statements',
      '/claims/certificates',
      '/claims/tracking',
      '/claims/cat-events',
      '/billing',
      '/billing/reconciliation',
      '/billing/write-offs',
      '/billing/account-currents',
      '/billing/commission',
      '/reinsurance',
      '/finance',
      '/documents',
      '/compliance',
      '/compliance/complaints',
      '/compliance/fiscal',
      '/compliance/submissions',
      '/compliance/returns',
      '/compliance/dsar',
      '/reports',
      '/products',
      '/rating',
      '/admin/packs',
      '/admin/config',
      '/admin/migration',
      '/admin/ai',
      '/admin/approvals',
      '/admin/audit',
    ]);
  });
});
