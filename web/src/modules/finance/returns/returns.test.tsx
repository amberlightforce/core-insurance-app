import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import { ReturnDetailPage } from './ReturnDetailPage';
import { ReturnsListPage } from './ReturnsListPage';
import type { ReturnView } from './types';

vi.setConfig({ testTimeout: 60_000 });

function signIn(id: string) {
  sessionStorage.setItem(
    'coreins.devSession',
    JSON.stringify({
      accessToken: 'test-token',
      expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id, name: id, roles: ['Staff.Finance'] },
    }),
  );
}

beforeEach(() => {
  signIn('fin-maker');
});
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

const returnId = 'b0000000-1111-4222-8333-000000000001';
const view = (over: Partial<ReturnView> = {}): ReturnView => ({
  returnId,
  period: '2026-10',
  taxCode: 'IPT',
  versionNo: 1,
  status: 'DRAFT',
  currency: 'EUR',
  ledgerAmount: '1200.00',
  bilAmount: '1200.00',
  adjustmentsTotal: '0.00',
  netPayable: '1200.00',
  reconciliation: 'MATCHED',
  legalStatus: 'PendingOpinion',
  provisional: true,
  createdBy: 'fin-maker',
  adjustments: [],
  ...over,
});
const getRoute = (v: ReturnView) => ({
  method: 'GET',
  path: `/api/fin/v1/tax-returns/${returnId}`,
  respond: () => ({ body: { return: v } }),
});
const detail = () =>
  renderScreen(<ReturnDetailPage />, {
    path: '/finance/returns/:id',
    url: `/finance/returns/${returnId}`,
  });

describe('ReturnsListPage', () => {
  it('lists tax returns with stage and net payable', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/fin/v1/tax-returns',
        respond: () => ({
          body: {
            items: [
              {
                returnId,
                period: '2026-10',
                taxCode: 'IPT',
                versionNo: 1,
                status: 'DRAFT',
                currency: 'EUR',
                netPayable: '1200.00',
                reconciliation: 'MATCHED',
                provisional: true,
              },
            ],
            nextCursor: null,
          },
        }),
      },
    ]);
    renderScreen(<ReturnsListPage />, { path: '/finance/returns', url: '/finance/returns' });
    expect(await screen.findByText('2026-10')).toBeInTheDocument();
    expect(screen.getByText('Προσωρινή')).toBeInTheDocument();
  });
});

describe('ReturnDetailPage', () => {
  it('shows the unsettled legal status clearly', async () => {
    mockApi([getRoute(view())]);
    detail();
    expect(
      await screen.findByText('Νομική κατάσταση PendingOpinion: προσωρινά ποσά'),
    ).toBeInTheDocument();
  });

  it('shows the server maker-checker refusal in the approval dialog', async () => {
    mockApi([
      getRoute(view({ submittedBy: 'fin-maker', submittedAt: '2026-11-02T09:00:00Z' })),
      {
        method: 'POST',
        path: '/api/fin/v1/tax-returns/transition',
        respond: () => problem(403, 'FIN-ERR-SOD', 'Forbidden', 'maker is not checker'),
      },
    ]);
    const { user } = detail();
    await user.click(await screen.findByRole('button', { name: 'Έγκριση' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(await within(dialog).findByRole('button', { name: 'Έγκριση' }));
    expect(await screen.findByText('FIN-ERR-SOD')).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('adds an adjustment with its reason', async () => {
    const api = mockApi([
      getRoute(view()),
      {
        method: 'POST',
        path: '/api/fin/v1/tax-returns/add-adjustment',
        respond: () => ({ body: { return: view({ adjustmentsTotal: '-10.00' }) } }),
      },
    ]);
    const { user } = detail();
    await user.click(await screen.findByRole('button', { name: 'Προσθήκη προσαρμογής' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: /Ποσό/ }), '-10.00');
    await user.type(within(dialog).getByRole('textbox', { name: /Αιτιολογία/ }), 'Διόρθωση');
    await user.click(within(dialog).getByRole('button', { name: 'Προσθήκη προσαρμογής' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/fin/v1/tax-returns/add-adjustment')[0]?.body).toEqual({
        returnId,
        amount: '-10.00',
        reason: 'Διόρθωση',
      });
    });
  });

  it('offers filing and payment only at the right stage', async () => {
    mockApi([getRoute(view({ status: 'FILED', filingReference: 'F-1', filedBy: 'x' }))]);
    detail();
    expect(await screen.findByRole('button', { name: 'Αίτημα πληρωμής' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Καταγραφή υποβολής' })).toBeNull();
  });
});
