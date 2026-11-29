import { screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import type { WriteOffView } from '../writeoffs/api';
import { WriteOffsPage } from '../writeoffs/WriteOffsPage';
import type { ReconciliationBankResponse, ReconciliationInvariantsResponse } from './api';
import { ReconciliationPage } from './ReconciliationPage';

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

function fileInput(container: HTMLElement): HTMLInputElement {
  const input = container.querySelector<HTMLInputElement>('input[type="file"]');
  if (!input) throw new Error('no file input');
  return input;
}

const eur = (amount: string) => ({ amount, currency: 'EUR' });

const statement: ReconciliationBankResponse = {
  status: 'BREAKS',
  duplicate: false,
  statement: {
    statementId: 'a0000000-1111-4222-8333-000000000001',
    maskedBankAccount: 'GR16 **** 0695',
    statementRef: 'STMT-1',
    format: 'CSV',
    currency: 'EUR',
    fromDate: '2026-11-01',
    toDate: '2026-11-02',
    lineCount: 2,
    matchedCount: 1,
    partialCount: 0,
    suspenseCount: 1,
    unmatchedCount: 0,
  },
  lines: [
    {
      lineNo: 1,
      direction: 'CREDIT',
      bookingDate: '2026-11-01',
      amount: eur('100.00'),
      reference: 'INV-0001',
      status: 'MATCHED',
    },
    {
      lineNo: 2,
      direction: 'CREDIT',
      bookingDate: '2026-11-02',
      amount: eur('55.00'),
      reference: 'UNKNOWN',
      status: 'SUSPENSE',
    },
  ],
  breaks: [{ kind: 'IN_SUSPENSE', lineNo: 2, amount: eur('55.00'), reference: 'UNKNOWN' }],
};

const invariants: ReconciliationInvariantsResponse = {
  status: 'FAIL',
  asOf: '2026-11-29',
  breaks: 2,
  results: [
    { invariantId: 'INV-01', name: 'Ledger balances', status: 'PASS', breakCount: 0, samples: [] },
    { invariantId: 'INV-02', name: 'Open items', status: 'FAIL', breakCount: 2, samples: ['x'] },
  ],
};

describe('ReconciliationPage', () => {
  it('imports a CSV statement and shows the breaks and the lines', async () => {
    const api = mockApi([
      {
        method: 'POST',
        path: '/api/bil/v1/reconciliation/bank',
        respond: () => ({ body: statement }),
      },
    ]);
    const { container, user } = renderScreen(<ReconciliationPage />, {
      path: '/billing/reconciliation',
      url: '/billing/reconciliation',
    });
    await user.type(
      await screen.findByLabelText(/Ίδιος τραπεζικός λογαριασμός/),
      'GR1601101250000000012300695',
    );
    const input = container.querySelector('input[type="file"]');
    expect(input).not.toBeNull();
    await user.upload(
      input as HTMLInputElement,
      new File(['bookingDate,valueDate,amount,currency,reference,endToEndId\n'], 'stmt.csv', {
        type: 'text/csv',
      }),
    );
    await user.click(screen.getByRole('button', { name: 'Εισαγωγή και συμφωνία' }));
    expect(await screen.findByRole('grid', { name: 'Γραμμές κίνησης' })).toBeInTheDocument();
    expect(screen.getByRole('grid', { name: 'Διαφορές που θέλουν χειρισμό' })).toBeInTheDocument();
    const [call] = api.callsTo('POST', '/api/bil/v1/reconciliation/bank');
    expect(call?.headers.get('Idempotency-Key')).toMatch(/^[0-9a-f-]{36}$/);
    expect(call?.body).toMatchObject({ format: 'CSV', bankAccount: 'GR1601101250000000012300695' });
  });

  it('shows the fail-closed 503 problem when no bank-file store is bound', async () => {
    mockApi([
      {
        method: 'POST',
        path: '/api/bil/v1/reconciliation/bank',
        respond: () =>
          problem(503, 'BIL-ERR-METHOD-UNAVAILABLE', 'Δεν υπάρχει χώρος αρχείων τράπεζας'),
      },
    ]);
    const { container, user } = renderScreen(<ReconciliationPage />, {
      path: '/billing/reconciliation',
      url: '/billing/reconciliation',
    });
    await user.type(await screen.findByLabelText(/Ίδιος τραπεζικός λογαριασμός/), 'GR16');
    await user.upload(fileInput(container), new File(['x'], 'stmt.csv', { type: 'text/csv' }));
    await user.click(screen.getByRole('button', { name: 'Εισαγωγή και συμφωνία' }));
    expect(await screen.findByText('Η κίνηση δεν μπόρεσε να εισαχθεί')).toBeInTheDocument();
  });

  it('runs the invariants and lists each result', async () => {
    const api = mockApi([
      {
        method: 'POST',
        path: '/api/bil/v1/reconciliation/invariants',
        respond: () => ({ body: invariants }),
      },
    ]);
    const { user } = renderScreen(<ReconciliationPage />, {
      path: '/billing/reconciliation',
      url: '/billing/reconciliation',
    });
    await user.click(await screen.findByRole('button', { name: 'Εκτέλεση αναλλοίωτων' }));
    const grid = await screen.findByRole('grid', { name: 'Αναλλοίωτα υποκαθολικού' });
    expect(within(grid).getByText('INV-02')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/bil/v1/reconciliation/invariants')).toHaveLength(1);
  });
});

const makerId = 'e0000000-1111-4222-8333-0000000000aa';
const writeOff = (over: Partial<WriteOffView> = {}): WriteOffView => ({
  writeOffId: 'b0000000-1111-4222-8333-000000000001',
  billingAccountId: 'c0000000-1111-4222-8333-000000000001',
  invoiceId: 'd0000000-1111-4222-8333-000000000001',
  invoiceNumber: 'INV-0001',
  amount: eur('12.50'),
  kind: 'MANUAL',
  state: 'PROPOSED',
  reasonCode: 'SMALL_BALANCE',
  proposedBy: makerId,
  proposedAt: '2026-11-28T09:00:00Z',
  recordVersion: 1,
  ...over,
});

describe('WriteOffsPage', () => {
  const list = (items: WriteOffView[]) => ({
    method: 'GET' as const,
    path: '/api/bil/v1/write-offs',
    respond: () => ({ body: { items } }),
  });

  it('lets the billing manager approve; the request carries the id and the decision', async () => {
    signIn('billingmgr', ['Staff.BillingManager']);
    const api = mockApi([
      list([writeOff()]),
      {
        method: 'POST',
        path: '/api/bil/v1/write-offs/decide',
        respond: () => ({
          body: { writeOff: writeOff({ state: 'APPROVED' }), postingPreview: [] },
        }),
      },
    ]);
    const { user } = renderScreen(<WriteOffsPage />, {
      path: '/billing/write-offs',
      url: '/billing/write-offs',
    });
    const [approve] = await screen.findAllByRole('button', { name: 'Έγκριση' });
    await user.click(approve ?? document.body);
    await user.click(
      await within(await screen.findByRole('dialog')).findByRole('button', { name: 'Έγκριση' }),
    );
    await vi.waitFor(() => {
      expect(api.callsTo('POST', '/api/bil/v1/write-offs/decide')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/bil/v1/write-offs/decide')[0]?.body).toEqual({
      writeOffId: 'b0000000-1111-4222-8333-000000000001',
      decision: 'APPROVE',
    });
  });

  it('hides approve from the proposer and says so', async () => {
    signIn(makerId, ['Staff.BillingManager']);
    mockApi([list([writeOff()])]);
    renderScreen(<WriteOffsPage />, { path: '/billing/write-offs', url: '/billing/write-offs' });
    expect((await screen.findAllByText('Την προτείνατε εσείς')).length).toBeGreaterThan(0);
    expect(screen.queryByRole('button', { name: 'Έγκριση' })).toBeNull();
  });

  it('offers posting of an approved write-off to billing staff, not approve', async () => {
    mockApi([list([writeOff({ state: 'APPROVED' })])]);
    renderScreen(<WriteOffsPage />, { path: '/billing/write-offs', url: '/billing/write-offs' });
    expect((await screen.findAllByRole('button', { name: 'Καταχώρηση' })).length).toBeGreaterThan(
      0,
    );
    expect(screen.queryByRole('button', { name: 'Έγκριση' })).toBeNull();
  });
});
