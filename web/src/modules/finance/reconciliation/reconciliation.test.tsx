import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import type { ReconBreak, ReconDefinition, ReconRun } from './api';
import { BreakDetailPage } from './BreakDetailPage';
import { ReconListPage } from './ReconListPage';

vi.setConfig({ testTimeout: 60_000 });

beforeEach(() => {
  sessionStorage.setItem(
    'coreins.devSession',
    JSON.stringify({
      accessToken: 'test-token',
      expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id: 'fin-1', name: 'fin-1', roles: ['Staff.Finance'] },
    }),
  );
});
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

const breakId = 'c0000000-1111-4222-8333-000000000001';
const run: ReconRun = {
  runId: 'd0000000-1111-4222-8333-000000000001',
  definition: 'BIL_PREMIUM',
  period: '2026-10',
  runNo: 2,
  state: 'BREAKS',
  ranBy: 'fin-1',
  ranAt: '2026-11-02T09:00:00Z',
  openBreaks: 1,
  currencies: [
    {
      currency: 'USD',
      sourceAmount: '1000.00',
      ledgerAmount: '900.00',
      difference: '100.00',
      ledgerCount: 3,
    },
  ],
};
const definition: ReconDefinition = {
  code: 'BIL_PREMIUM',
  description: 'Billed premium against premium receivable',
  sourceModule: 'BIL',
  ledgerAccounts: ['1100'],
  latestRun: run,
  openBreaks: 1,
  acceptedBreaks: 0,
};
const brk = (over: Partial<ReconBreak> = {}): ReconBreak => ({
  breakId,
  runId: run.runId,
  definition: 'BIL_PREMIUM',
  period: '2026-10',
  currency: 'USD',
  kind: 'AMOUNT',
  state: 'OPEN',
  sourceAmount: '1000.00',
  ledgerAmount: '900.00',
  difference: '100.00',
  ...over,
});
const routes = (breaks: ReconBreak[]) => [
  {
    method: 'GET',
    path: '/api/fin/v1/reconciliation/detail',
    respond: () => ({ body: { period: '2026-10', definitions: [definition], runs: [run] } }),
  },
  {
    method: 'GET',
    path: '/api/fin/v1/reconciliation/breaks',
    respond: () => ({ body: { items: breaks, nextCursor: null } }),
  },
];

describe('ReconListPage', () => {
  it('shows breaks in the row own currency, not EUR', async () => {
    mockApi(routes([brk()]));
    const { user } = renderScreen(<ReconListPage />, {
      path: '/finance/reconciliation',
      url: '/finance/reconciliation',
    });
    await user.clear(await screen.findByRole('textbox', { name: /Περίοδος/ }));
    await user.type(screen.getByRole('textbox', { name: /Περίοδος/ }), '2026-10');
    expect(await screen.findByText(/100,00/)).toBeInTheDocument();
    expect(document.body.textContent).toContain('$');
    expect(document.body.textContent).not.toContain('€');
  });

  it('runs all reconciliations with an idempotency key', async () => {
    const api = mockApi([
      ...routes([]),
      {
        method: 'POST',
        path: '/api/fin/v1/reconciliation/run',
        respond: () => ({ body: { runs: [run] } }),
      },
    ]);
    const { user } = renderScreen(<ReconListPage />, {
      path: '/finance/reconciliation',
      url: '/finance/reconciliation',
    });
    await user.clear(await screen.findByRole('textbox', { name: /Περίοδος/ }));
    await user.type(screen.getByRole('textbox', { name: /Περίοδος/ }), '2026-10');
    await user.click(screen.getByRole('button', { name: 'Εκτέλεση όλων των συμφωνιών' }));
    await waitFor(() => {
      const call = api.callsTo('POST', '/api/fin/v1/reconciliation/run')[0];
      expect(call?.body).toEqual({ period: '2026-10' });
      expect(call?.headers.get('Idempotency-Key')).toBeTruthy();
    });
  });

  it('accepts the open breaks for the close with a reason', async () => {
    const api = mockApi([
      ...routes([brk()]),
      {
        method: 'POST',
        path: '/api/fin/v1/close/accept-break',
        respond: () => ({ body: { period: '2026-10', state: 'OPEN', tasks: [] } }),
      },
    ]);
    const { user } = renderScreen(<ReconListPage />, {
      path: '/finance/reconciliation',
      url: '/finance/reconciliation',
    });
    await user.clear(await screen.findByRole('textbox', { name: /Περίοδος/ }));
    await user.type(screen.getByRole('textbox', { name: /Περίοδος/ }), '2026-10');
    const open = await screen.findByRole('button', { name: 'Αποδοχή ανοιχτών διαφορών' });
    await waitFor(() => {
      expect(open).toBeEnabled();
    });
    await user.click(open);
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Αποδοχή διαφορών' }));
    expect(await within(dialog).findByText('Συμπληρώστε αιτιολογία')).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /Αιτιολογία/ }), 'Χρονική διαφορά');
    await user.click(within(dialog).getByRole('button', { name: 'Αποδοχή διαφορών' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/fin/v1/close/accept-break')[0]?.body).toEqual({
        period: '2026-10',
        reason: 'Χρονική διαφορά',
      });
    });
  });
});

describe('BreakDetailPage', () => {
  const detail = () =>
    renderScreen(<BreakDetailPage />, {
      path: '/finance/reconciliation/breaks/:id',
      url: `/finance/reconciliation/breaks/${breakId}?period=2026-10`,
    });

  it('clears an open break with a reason', async () => {
    const api = mockApi([
      ...routes([brk()]),
      {
        method: 'POST',
        path: '/api/fin/v1/reconciliation/match',
        respond: () => ({ body: { break: brk({ state: 'RESOLVED' }) } }),
      },
    ]);
    const { user } = detail();
    await user.click(await screen.findByRole('button', { name: 'Εξήγηση και εκκαθάριση' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(
      within(dialog).getByRole('textbox', { name: /Αιτιολογία/ }),
      'Εκκρεμεί εγγραφή',
    );
    await user.click(within(dialog).getByRole('button', { name: 'Εκκαθάριση διαφοράς' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/fin/v1/reconciliation/match')[0]?.body).toEqual({
        breakId,
        reason: 'Εκκρεμεί εγγραφή',
      });
    });
  });

  it('shows the server refusal in place', async () => {
    mockApi([
      ...routes([brk()]),
      {
        method: 'POST',
        path: '/api/fin/v1/reconciliation/match',
        respond: () => problem(409, 'FIN-ERR-STALE', 'Conflict', 'already decided'),
      },
    ]);
    const { user } = detail();
    await user.click(await screen.findByRole('button', { name: 'Εξήγηση και εκκαθάριση' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: /Αιτιολογία/ }), 'x');
    await user.click(within(dialog).getByRole('button', { name: 'Εκκαθάριση διαφοράς' }));
    expect(await screen.findByText('FIN-ERR-STALE')).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('offers no actions on a decided break and shows who decided', async () => {
    mockApi(
      routes([
        brk({
          state: 'ACCEPTED',
          decidedBy: 'fin-2',
          decidedAt: '2026-11-03T10:00:00Z',
          reason: 'Timing',
        }),
      ]),
    );
    detail();
    expect(await screen.findByText('fin-2')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Εξήγηση και εκκαθάριση' })).toBeNull();
  });
});
