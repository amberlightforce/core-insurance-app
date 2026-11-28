import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import { PlanSection } from '../PlanSection';
import { MandateDetailPage } from './MandateDetailPage';
import { MandatesPage } from './MandatesPage';

vi.setConfig({ testTimeout: 60_000 });

const account = 'acc00000-1111-4222-8333-000000000001';
const party = 'pty00000-1111-4222-8333-000000000001';
const mandateId = 'm0000000-1111-4222-8333-000000000001';
const termId = 'term0000-1111-4222-8333-000000000001';

const mandate = {
  mandateId,
  billingAccountId: account,
  payerPartyId: party,
  instrumentId: 'ins00000-1111-4222-8333-000000000001',
  mandateReference: 'UMR-1',
  scheme: 'SEPA_CORE',
  sequenceType: 'FRST',
  status: 'DRAFT',
  maskedIban: 'GR16************0001',
  amendmentCount: 0,
  origin: 'NATIVE',
};

beforeEach(() => {
  sessionStorage.setItem(
    'coreins.devSession',
    JSON.stringify({
      accessToken: 'test-token',
      expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id: 'billing', name: 'billing', roles: ['Staff.Billing'] },
    }),
  );
});
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

describe('mandates', () => {
  it('lists mandates from the mandate table with a masked IBAN and sequence type', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/bil/v1/mandates',
        respond: () => ({
          body: {
            items: [
              {
                ...mandate,
                status: 'ACTIVE',
                sequenceType: 'RCUR',
                firstUsedAt: '2026-11-01T08:00:00Z',
              },
            ],
            nextCursor: null,
            limit: 100,
          },
        }),
      },
    ]);
    renderScreen(<MandatesPage />, { path: '/billing/mandates', url: '/billing/mandates' });
    const grid = await screen.findByRole('grid');
    expect(within(grid).getByText('UMR-1')).toBeInTheDocument();
    expect(within(grid).getByText('GR16************0001')).toBeInTheDocument();
    expect(within(grid).getByText('RCUR')).toBeInTheDocument();
  });

  it('signs a draft mandate with an idempotency key', async () => {
    const posts: { body: unknown; key: string | null }[] = [];
    mockApi([
      {
        method: 'GET',
        path: `/api/bil/v1/mandates/${mandateId}`,
        respond: () => ({ body: { mandate } }),
      },
      {
        method: 'GET',
        path: '/api/bil/v1/payment-instruments',
        respond: () => ({ body: { items: [], nextCursor: null, limit: 100 } }),
      },
      {
        method: 'POST',
        path: '/api/bil/v1/mandates/sign',
        respond: (request) => {
          posts.push({ body: request.body, key: request.headers.get('Idempotency-Key') });
          return { body: { mandate: { ...mandate, status: 'ACTIVE' } } };
        },
      },
    ]);
    renderScreen(<MandateDetailPage />, {
      path: '/billing/mandates/:mandateId',
      url: `/billing/mandates/${mandateId}`,
    });
    const evidence = await screen.findByRole('textbox', { name: /τεκμηρίου υπογραφής/ });
    await userEvent.type(evidence, 'EV-77');
    await userEvent.click(screen.getByRole('button', { name: 'Καταχώριση υπογραφής' }));
    await vi.waitFor(() => {
      expect(posts).toHaveLength(1);
    });
    expect(posts[0]?.key).toBeTruthy();
    expect(posts[0]?.body).toMatchObject({ mandateId, signatureEvidenceId: 'EV-77' });
  });

  it('shows the no-permission problem when listing is forbidden', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/bil/v1/mandates',
        respond: () => ({ status: 403, body: problem(403, 'FORBIDDEN', 'Forbidden') }),
      },
    ]);
    renderScreen(<MandatesPage />, { path: '/billing/mandates', url: '/billing/mandates' });
    expect(await screen.findByRole('alert')).toBeInTheDocument();
  });
});

describe('plan section', () => {
  it('previews a schedule whose total is the sum of the instalments', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/bil/v1/billing-ops/plan-instances',
        respond: () => ({
          body: {
            items: [
              {
                planInstanceId: 'p1',
                termId,
                billingAccountId: account,
                policyNumber: 'POL-100',
                termNumber: 1,
                productCode: 'MOTOR',
                planCode: 'ANNUAL',
                method: 'BANK_TRANSFER',
              },
            ],
            nextCursor: null,
            limit: 100,
          },
        }),
      },
      {
        method: 'GET',
        path: '/api/bil/v1/payment-plans',
        respond: () => ({
          body: {
            plans: [
              { planCode: 'ANNUAL', planVersion: '1', instalments: 1, intervalMonths: 12 },
              { planCode: 'QUARTERLY', planVersion: '1', instalments: 4, intervalMonths: 3 },
            ],
            exclusions: [],
          },
        }),
      },
      {
        method: 'POST',
        path: '/api/bil/v1/billing-preview/compute',
        respond: () => ({
          body: {
            planCode: 'ANNUAL',
            fullSchedule: [
              {
                instalmentNo: 1,
                dueDate: '2026-12-01',
                amount: { amount: '60.00', currency: 'EUR' },
                byCategory: [],
              },
              {
                instalmentNo: 2,
                dueDate: '2027-03-01',
                amount: { amount: '40.00', currency: 'EUR' },
                byCategory: [],
              },
            ],
            firstDue: { dueDate: '2026-12-01', amount: { amount: '60.00', currency: 'EUR' } },
            total: { amount: '100.00', currency: 'EUR' },
          },
        }),
      },
    ]);
    renderScreen(<PlanSection accountId={account} />, { path: '/x', url: '/x' });
    await userEvent.click(await screen.findByRole('button', { name: 'Προεπισκόπηση δόσεων' }));
    const grid = await screen.findByRole('grid');
    expect(within(grid).getByText('60,00 €')).toBeInTheDocument();
    expect(within(grid).getByText('40,00 €')).toBeInTheDocument();
    expect(screen.getAllByText(/100,00/).length).toBeGreaterThan(0);
  });
});
