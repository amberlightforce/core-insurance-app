import { screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import i18n from '../i18n';
import { mockApi, renderScreen } from '../test/mockApi';
import { AppPalette } from './AppPalette';
import { routeForObject } from './paletteApi';

vi.setConfig({ testTimeout: 60_000 });

beforeEach(async () => {
  await i18n.changeLanguage('el');
});
afterEach(() => {
  vi.unstubAllGlobals();
});

const groups = [
  {
    kind: 'POLICY',
    module: 'POL',
    available: true,
    hasMore: false,
    items: [
      {
        id: 'p1',
        title: 'POL000000001',
        subtitle: 'MTPL',
        status: null,
        objectRef: 'POL/Policy/11111111-1111-1111-1111-111111111111',
      },
    ],
  },
  { kind: 'CLAIM', module: 'CLM', available: false, hasMore: false, items: [] },
];

function routes() {
  return [
    {
      method: 'GET',
      path: '/api/wrk/v1/palette/query',
      respond: () => ({
        body: {
          items: [
            {
              id: 'pol.new',
              module: 'POL',
              title: 'Νέα προσφορά',
              route: '/x',
              section: 'COMMAND',
            },
          ],
        },
      }),
    },
    {
      method: 'GET',
      path: '/api/wrk/v1/recent-items',
      respond: () => ({
        body: {
          groupedResults: [
            { objectRef: 'CLM/Claim/22222222-2222-2222-2222-222222222222', label: 'CLM000000007' },
          ],
        },
      }),
    },
    {
      method: 'POST',
      path: '/api/wrk/v1/search/global',
      respond: () => ({ body: { groupedResults: groups } }),
    },
  ];
}

describe('AppPalette', () => {
  it('shows recent items first, then searches every source as the user types', async () => {
    const api = mockApi(routes());
    const { user } = renderScreen(<AppPalette isOpen onOpenChange={vi.fn()} navItems={[]} />, {
      path: '/',
      url: '/',
    });
    expect(await screen.findByRole('menuitem', { name: /CLM000000007/ })).toBeInTheDocument();
    await user.type(screen.getByRole('searchbox'), 'POL0000');
    expect(await screen.findByRole('menuitem', { name: /POL000000001/ })).toBeInTheDocument();
    // A failed source is reported once, not as an error.
    expect(
      await screen.findByText(/Ζημίες/, { selector: '[role=menuitem] *' }),
    ).toBeInTheDocument();
    const [search] = api.callsTo('POST', '/api/wrk/v1/search/global').slice(-1);
    expect(search?.body).toMatchObject({ query: 'POL0000', limitPerSource: 5 });
    await waitFor(() => {
      expect(api.callsTo('GET', '/api/wrk/v1/palette/query').length).toBe(1);
    });
  });

  it('opens a hit on its object page', async () => {
    mockApi(routes());
    const { user } = renderScreen(<AppPalette isOpen onOpenChange={vi.fn()} navItems={[]} />, {
      path: '/',
      url: '/',
    });
    await user.type(await screen.findByRole('searchbox'), 'POL0000');
    await user.click(await screen.findByRole('menuitem', { name: /POL000000001/ }));
    expect(screen.getByTestId('location')).toHaveTextContent(
      '/policies/11111111-1111-1111-1111-111111111111',
    );
  });
});

describe('routeForObject', () => {
  it('maps object references to pages', () => {
    expect(routeForObject('PTY/Party/abc')).toBe('/parties/abc');
    expect(routeForObject('CLM/Claim/abc')).toBe('/claims/abc');
    expect(routeForObject('POL/Job/abc')).toBe('/policies/quotes/abc');
    expect(routeForObject('XXX/Other/abc')).toBeNull();
    expect(routeForObject('bad')).toBeNull();
  });
});
