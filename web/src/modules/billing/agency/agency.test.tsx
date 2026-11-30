import { screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import { AccountCurrentDetailPage } from './AccountCurrentDetailPage';
import { AccountCurrentsPage } from './AccountCurrentsPage';
import type {
  AccountCurrentStatement,
  CommissionLine,
  CommissionRunPaymentsResponse,
  CommissionStatement,
} from './api';
import { CommissionPage } from './CommissionPage';

vi.setConfig({ testTimeout: 60_000 });

function signIn(id: string, roles: string[]) {
  sessionStorage.setItem(
    'coreins.devSession',
    JSON.stringify({
      accessToken: 'test-token',
      expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id, name: id, roles },
    }),
  );
}

beforeEach(() => {
  signIn('billing', ['Staff.Billing']);
});
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

const eur = (amount: string) => ({ amount, currency: 'EUR' });

const statement: AccountCurrentStatement = {
  statementId: 'AG-001~2026-10~EUR',
  producerCode: 'AG-001',
  period: '2026-10',
  periodFrom: '2026-10-01',
  periodTo: '2026-10-31',
  currency: 'EUR',
  state: 'OPEN',
  premiumBilled: eur('1000.00'),
  commission: eur('100.00'),
  collected: eur('600.00'),
  balance: eur('300.00'),
  itemCount: 2,
  disputedCount: 0,
};

const itemA = '10000000-1111-4222-8333-000000000001';
const itemB = '10000000-1111-4222-8333-000000000002';

describe('AccountCurrentsPage', () => {
  it('lists the statements and sends the filter as query parameters', async () => {
    const api = mockApi([
      {
        method: 'GET',
        path: '/api/bil/v1/account-currents',
        respond: () => ({ body: { items: [{ statement }] } }),
      },
    ]);
    const { user } = renderScreen(<AccountCurrentsPage />, {
      path: '/billing/account-currents',
      url: '/billing/account-currents',
    });
    const grid = await screen.findByRole('grid', { name: 'Καταστάσεις' });
    expect(within(grid).getByText('AG-001')).toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: /Κωδικός παραγωγού/ }), 'AG-001');
    await user.type(screen.getByRole('textbox', { name: /^Μήνας/ }), '2026-10');
    await user.click(screen.getByRole('button', { name: 'Εφαρμογή φίλτρου' }));
    await vi.waitFor(() => {
      const last = api.callsTo('GET', '/api/bil/v1/account-currents').at(-1);
      expect(last?.url.searchParams.get('producerCode')).toBe('AG-001');
      expect(last?.url.searchParams.get('period')).toBe('2026-10');
    });
  });
});

describe('AccountCurrentDetailPage', () => {
  it('disputes the selected items with a reason', async () => {
    const api = mockApi([
      {
        method: 'GET',
        path: '/api/bil/v1/account-currents/AG-001~2026-10~EUR',
        respond: () => ({
          body: {
            statement,
            items: [
              {
                itemId: itemA,
                kind: 'COLLECTION',
                invoiceNumber: 'INV-0001',
                collectedOn: '2026-10-05',
                billed: eur('500.00'),
                collected: eur('300.00'),
                status: 'APPLIED',
                disputed: false,
              },
              {
                itemId: itemB,
                kind: 'COLLECTION',
                invoiceNumber: 'INV-0002',
                collectedOn: '2026-10-06',
                billed: eur('500.00'),
                collected: eur('300.00'),
                status: 'APPLIED',
                disputed: true,
              },
            ],
          },
        }),
      },
      {
        method: 'POST',
        path: '/api/bil/v1/account-currents/dispute',
        respond: () => ({
          body: {
            dispute: {
              disputeId: '20000000-1111-4222-8333-000000000001',
              statementId: 'AG-001~2026-10~EUR',
              producerCode: 'AG-001',
              period: '2026-10',
              reason: 'Wrong amount',
              state: 'OPEN',
            },
            heldItems: [itemA],
          },
        }),
      },
    ]);
    const { user } = renderScreen(<AccountCurrentDetailPage />, {
      path: '/billing/account-currents/:statementId',
      url: `/billing/account-currents/${encodeURIComponent('AG-001~2026-10~EUR')}`,
    });
    const grid = await screen.findByRole('grid', { name: 'Εισπραχθείσες εγγραφές' });
    const boxes = within(grid).getAllByRole('checkbox');
    // The first checkbox is «select all»; the disputed row cannot be selected.
    const firstRow = boxes.at(1);
    if (!firstRow) throw new Error('no row checkbox');
    await user.click(firstRow);
    await user.click(await screen.findByRole('button', { name: 'Αμφισβήτηση επιλεγμένων' }));
    await user.type(await screen.findByLabelText(/Αιτιολογία/), 'Wrong amount');
    await user.click(screen.getByRole('button', { name: 'Άνοιγμα αμφισβήτησης' }));
    expect(await screen.findByText(/δεσμεύτηκε από την αμφισβήτηση/)).toBeInTheDocument();
    const [call] = api.callsTo('POST', '/api/bil/v1/account-currents/dispute');
    expect(call?.headers.get('Idempotency-Key')).toMatch(/^[0-9a-f-]{36}$/);
    expect(call?.body).toEqual({
      statementId: 'AG-001~2026-10~EUR',
      itemIds: [itemA],
      reason: 'Wrong amount',
    });
  });
});

const statementId = '30000000-1111-4222-8333-000000000001';
const commissionStatement = (over: Partial<CommissionStatement> = {}): CommissionStatement => ({
  statementId,
  producerCode: 'AG-001',
  period: '2026-10',
  currency: 'EUR',
  commission: eur('100.00'),
  earned: eur('120.00'),
  clawedBack: eur('-20.00'),
  lineCount: 1,
  state: 'CALCULATED',
  ...over,
});
const line: CommissionLine = {
  lineId: '40000000-1111-4222-8333-000000000001',
  kind: 'COMMISSION',
  producerCode: 'AG-001',
  period: '2026-10',
  currency: 'EUR',
  invoiceNumber: 'INV-0001',
  base: eur('1000.00'),
  sharePct: '100',
  ratePct: '10',
  commission: eur('100.00'),
  disputed: false,
};

function statementsRoute(state: CommissionStatement['state']) {
  return {
    method: 'GET',
    path: '/api/bil/v1/commission/statements',
    respond: () => ({
      body: { items: [{ statement: commissionStatement({ state }), lines: [line] }] },
    }),
  };
}

describe('CommissionPage', () => {
  it('offers approval to a billing manager only', async () => {
    mockApi([statementsRoute('CALCULATED')]);
    renderScreen(<CommissionPage />, { path: '/billing/commission', url: '/billing/commission' });
    await screen.findByRole('grid', { name: 'Καταστάσεις προμηθειών' });
    expect(screen.queryByRole('button', { name: 'Έγκριση' })).toBeNull();
  });

  it('approves a statement as a billing manager and shows the refusal of the same person', async () => {
    signIn('manager', ['Staff.BillingManager']);
    const api = mockApi([
      statementsRoute('CALCULATED'),
      {
        method: 'POST',
        path: '/api/bil/v1/commission/approve',
        respond: () =>
          problem(
            403,
            'BIL-ERR-COMMISSION-SELF-APPROVAL',
            'The approver calculated lines of the statement',
          ),
      },
    ]);
    const { user } = renderScreen(<CommissionPage />, {
      path: '/billing/commission',
      url: '/billing/commission',
    });
    await user.click(await screen.findByRole('button', { name: 'Έγκριση' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Έγκριση' }));
    expect(await within(dialog).findByText('Η κατάσταση δεν εγκρίθηκε')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/bil/v1/commission/approve')[0]?.body).toEqual({
      statementId,
    });
  });

  it('runs payments and explains a zero-net outcome', async () => {
    const response: CommissionRunPaymentsResponse = {
      outcome: 'ZERO_NET',
      statement: commissionStatement({ state: 'APPROVED' }),
      paidLines: [],
      heldLines: [],
      gross: eur('100.00'),
      offset: eur('100.00'),
      net: eur('0.00'),
    };
    const api = mockApi([
      statementsRoute('APPROVED'),
      {
        method: 'POST',
        path: '/api/bil/v1/commission/run-payments',
        respond: () => ({ body: response }),
      },
    ]);
    const { user } = renderScreen(<CommissionPage />, {
      path: '/billing/commission',
      url: '/billing/commission',
    });
    await user.click(await screen.findByRole('button', { name: 'Πληρωμή' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(
      within(dialog).getByLabelText(/Κωδικός δικαιούχου/),
      '50000000-1111-4222-8333-000000000001',
    );
    await user.type(
      within(dialog).getByLabelText(/Κωδικός τραπεζικού λογαριασμού/),
      '60000000-1111-4222-8333-000000000001',
    );
    await user.click(within(dialog).getByRole('button', { name: 'Πληρωμή προμήθειας' }));
    expect((await screen.findAllByText('Συμψηφίστηκε πλήρως')).length).toBeGreaterThan(0);
    expect(api.callsTo('POST', '/api/bil/v1/commission/run-payments')[0]?.body).toMatchObject({
      producerCode: 'AG-001',
      period: '2026-10',
      currency: 'EUR',
    });
  });

  it('calculates a month and simulates a draft rate', async () => {
    const api = mockApi([
      {
        method: 'GET',
        path: '/api/bil/v1/commission/statements',
        respond: () => ({ body: { items: [] } }),
      },
      {
        method: 'POST',
        path: '/api/bil/v1/commission/calculate',
        respond: () => ({
          body: { statements: [commissionStatement()], addedLines: [line], skipped: [] },
        }),
      },
      {
        method: 'POST',
        path: '/api/bil/v1/commission/simulate',
        respond: () => ({
          body: {
            base: eur('1000.00'),
            currentCommission: eur('100.00'),
            draftCommission: eur('120.00'),
            difference: eur('20.00'),
            itemCount: 3,
          },
        }),
      },
    ]);
    const { user } = renderScreen(<CommissionPage />, {
      path: '/billing/commission',
      url: '/billing/commission',
    });
    const calc = await screen.findByRole('form', { name: 'Υπολογισμός μήνα' });
    await user.type(within(calc).getByLabelText(/Κωδικός παραγωγού/), 'AG-001');
    await user.click(within(calc).getByRole('button', { name: 'Υπολογισμός' }));
    expect(await screen.findByText(/Προστέθηκε 1 γραμμή/)).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/bil/v1/commission/calculate')[0]?.body).toMatchObject({
      producerCode: 'AG-001',
      currency: 'EUR',
    });

    const sim = screen.getByRole('form', { name: 'Προσομοίωση προσχέδιου ποσοστού' });
    await user.type(within(sim).getByLabelText(/Κωδικός παραγωγού/), 'AG-001');
    await user.type(within(sim).getByLabelText(/Προσχέδιο ποσοστού/), '12');
    await user.click(within(sim).getByRole('button', { name: 'Προσομοίωση' }));
    expect(await within(sim).findByText('Διαφορά')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/bil/v1/commission/simulate')[0]?.body).toMatchObject({
      draftRatePct: '12.0000',
    });
  });
});
