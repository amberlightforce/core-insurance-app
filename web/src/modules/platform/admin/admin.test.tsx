import { screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { adminNavItem, currentNavItem, defaultNavItems } from '../../../app-shell/navigation';
import i18n from '../../../i18n';
import { expectNoA11yViolations } from '../../../test/axe';
import { mockApi, renderScreen } from '../../../test/mockApi';
import { AdminHomePage } from './AdminHomePage';
import { adminTiles } from './tiles';

const session = vi.hoisted(() => ({ roles: ['Platform.Admin'] as string[] }));
vi.mock('../../../dev-auth/devAuth', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../../dev-auth/devAuth')>()),
  useDevSession: () => ({
    user: { id: 'su', actorKey: 'USER:dev:su', name: 'Synthetic admin', roles: session.roles },
  }),
}));
vi.setConfig({ testTimeout: 60_000 });

const routes = () => [
  {
    method: 'POST',
    path: '/api/plt/v1/ai-toggle/resolve',
    respond: (r: { body: unknown }) => ({
      body: {
        featureId: (r.body as { featureId: string }).featureId,
        enabled: true,
        allowed: true,
        killSwitchActive: false,
        registerStatus: 'APPROVED',
      },
    }),
  },
  {
    method: 'GET',
    path: '/api/mkt/v1/packs',
    respond: () => ({
      body: {
        items: [
          {
            packId: '11111111-1111-4111-8111-111111111111',
            pack: 'GR',
            scope: 'COUNTRY',
            versions: [],
            activeVersions: [
              {
                legalEntity: 'GR01',
                version: '2.1.0',
                activationId: '22222222-2222-4222-8222-222222222222',
                activeSince: '2026-01-01T00:00:00Z',
                configurationHash: 'a'.repeat(64),
              },
            ],
          },
        ],
        nextCursor: null,
      },
    }),
  },
];

beforeEach(async () => {
  session.roles = ['Platform.Admin'];
  await i18n.changeLanguage('en');
  mockApi(routes());
});

const render = () => renderScreen(<AdminHomePage />, { path: '/admin', url: '/admin' });

describe('admin settings home', () => {
  it('shows a tile for every admin screen the super user may open and the status strip', async () => {
    render();
    expect(await screen.findByRole('heading', { level: 1, name: 'Administration' })).toBeTruthy();
    expect(screen.getByRole('link', { name: /Market packs/ }).getAttribute('href')).toBe(
      '/admin/packs',
    );
    expect(screen.getByRole('link', { name: /AI control/ }).getAttribute('href')).toBe('/admin/ai');
    expect(await screen.findByText('GR 2.1.0')).toBeTruthy();
    await waitFor(() => {
      expect(screen.getByText('5 AI features on')).toBeTruthy();
    });
    await expectNoA11yViolations();
  });

  it('shows only the tiles and status of the caller roles', async () => {
    session.roles = ['Staff.MigrationManager'];
    render();
    expect(await screen.findByRole('link', { name: /Migration/ })).toBeTruthy();
    expect(screen.queryByRole('link', { name: /AI control/ })).toBeNull();
    expect(screen.queryByText('AI features')).toBeNull();
    expect(screen.queryByText('Active pack versions')).toBeNull();
  });

  it('tells a caller without admin roles that nothing is available', async () => {
    session.roles = ['Staff.Billing'];
    render();
    expect(await screen.findByText(/No administration screens/)).toBeTruthy();
  });

  it('lists only /admin/ entries, per role', () => {
    expect(adminTiles(defaultNavItems, ['Staff.Billing'])).toEqual([]);
    expect(
      adminTiles(defaultNavItems, ['Platform.Admin']).every((i) => i.to.startsWith('/admin/')),
    ).toBe(true);
  });
});

describe('current nav item (placeholder heading)', () => {
  it('resolves /admin and unknown admin children to the settings entry, not Home', () => {
    expect(currentNavItem('/admin')).toBe(adminNavItem);
    expect(currentNavItem('/admin/unbuilt')).toBe(adminNavItem);
    expect(currentNavItem('/admin/packs/abc').to).toBe('/admin/packs');
    expect(currentNavItem('/').id).toBe('home');
    expect(i18n.t(`shell:nav.${adminNavItem.id}`)).toBe('Administration');
  });
});
