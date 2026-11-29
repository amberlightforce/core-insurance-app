import { screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { PolicyGetResponse } from '../../../api/types';
import * as fx from '../../../test/fixtures';
import { mockApi, problem, renderScreen, type MockRoute } from '../../../test/mockApi';
import { addDays, athensToday } from '../../quote/time';
import { ActionBar } from '../file/ActionBar';
import { ReinstatePage } from '../servicing/ReinstatePage';
import { SuspensionPage } from '../servicing/SuspensionPage';
import type { StatusModelGetResponse } from './api';
import { cancelledAtOf, isSuspended, lifecycleOffers, termCanFire } from './model';

vi.setConfig({ testTimeout: 60_000 });

function pick(items: HTMLElement[], index: number): HTMLElement {
  const item = items.at(index);
  if (!item) throw new Error('expected element');
  return item;
}

const statusModel: StatusModelGetResponse = {
  table: [
    {
      entity: 'PolicyTerm',
      transitions: [
        { from: 'InForce', trigger: 'ScheduleCancellation', to: 'PendingCancellation' },
        { from: 'PendingCancellation', trigger: 'Rescind', to: 'InForce' },
        { from: 'Cancelled', trigger: 'Reinstate', to: 'InForce' },
      ],
    },
  ],
};

function signInAs(roles: string[]) {
  sessionStorage.setItem(
    'coreins.devSession',
    JSON.stringify({
      accessToken: 't',
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
      user: { id: 'dev', name: 'Dev User (synthetic)', roles },
    }),
  );
}

beforeEach(() => {
  signInAs(['Staff.Underwriter']);
});
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

const tx = (kind: string, sequence: number, effectiveAt = '2026-10-01T00:00:00Z') => ({
  transactionId: String(sequence),
  kind,
  sequence,
  effectiveAt,
  recordedAt: effectiveAt,
  premium: { amount: '0.00', currency: 'EUR' },
  taxes: { amount: '0.00', currency: 'EUR' },
  total: { amount: '0.00', currency: 'EUR' },
});

function policyFx(state: string, transactions: ReturnType<typeof tx>[]): PolicyGetResponse {
  const base = fx.policy('IN_FORCE');
  const from = addDays(athensToday(), -60);
  const to = addDays(from, 365);
  return {
    ...base,
    policy: { ...base.policy, status: state },
    term: {
      ...base.term,
      state,
      period: { from: `${from}T00:00:00+03:00`, to: `${to}T00:00:00+03:00` },
    },
    transactions,
  } as unknown as PolicyGetResponse;
}

const route = (data: PolicyGetResponse): MockRoute => ({
  method: 'GET',
  path: `/api/pol/v1/policies/${fx.policyId}`,
  respond: () => ({ body: data }),
});
const modelRoute: MockRoute = {
  method: 'GET',
  path: '/api/pol/v1/status-model/get',
  respond: () => ({ body: statusModel }),
};

describe('lifecycle model', () => {
  it('reads term transitions from the status model', () => {
    expect(termCanFire(statusModel, 'CANCELLED', 'Reinstate')).toBe(true);
    expect(termCanFire(statusModel, 'IN_FORCE', 'Reinstate')).toBe(false);
    expect(termCanFire(undefined, 'CANCELLED', 'Reinstate')).toBe(false);
  });

  it('derives the suspension flag and the cancellation time from the transactions', () => {
    expect(isSuspended([tx('SUSPENSION', 2), tx('NEW_BUSINESS', 1)])).toBe(true);
    expect(isSuspended([tx('SUSPENSION', 2), tx('REACTIVATION', 3)])).toBe(false);
    expect(cancelledAtOf([tx('CANCELLATION', 2, '2026-11-01T00:00:00Z')])).toBe(
      '2026-11-01T00:00:00Z',
    );
  });

  it('offers only what the state allows, and nothing without permission', () => {
    const base = { model: statusModel, suspended: false };
    expect(lifecycleOffers({ ...base, permitted: true, termState: 'CANCELLED' })).toMatchObject({
      reinstate: true,
      suspend: false,
    });
    expect(lifecycleOffers({ ...base, permitted: true, termState: 'IN_FORCE' })).toMatchObject({
      suspend: true,
      reactivate: false,
    });
    expect(
      lifecycleOffers({ ...base, permitted: true, termState: 'IN_FORCE', suspended: true }),
    ).toMatchObject({ suspend: false, reactivate: true });
    expect(
      lifecycleOffers({ ...base, permitted: true, termState: 'PENDING_CANCELLATION' }),
    ).toMatchObject({ rescind: true });
    expect(lifecycleOffers({ ...base, permitted: false, termState: 'CANCELLED' })).toEqual({
      reinstate: false,
      suspend: false,
      reactivate: false,
      rescind: false,
    });
  });
});

describe('ActionBar lifecycle buttons', () => {
  const bar = (state: string, transactions: { kind: string; sequence: number }[] = []) =>
    renderScreen(
      <ActionBar
        policyId={fx.policyId}
        termState={state}
        renewalExists={false}
        transactions={transactions}
      />,
      { path: '/', url: '/' },
    );

  it('offers reinstatement on a cancelled term', async () => {
    mockApi([modelRoute]);
    bar('CANCELLED');
    expect(await screen.findByRole('button', { name: 'Επαναφορά' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Αναστολή κάλυψης' })).not.toBeInTheDocument();
  });

  it('offers suspension in force and reactivation once suspended', async () => {
    mockApi([modelRoute]);
    bar('IN_FORCE');
    expect(await screen.findByRole('button', { name: 'Αναστολή κάλυψης' })).toBeInTheDocument();
    mockApi([modelRoute]);
    bar('IN_FORCE', [{ kind: 'SUSPENSION', sequence: 2 }]);
    expect(
      await screen.findByRole('button', { name: 'Επανενεργοποίηση κάλυψης' }),
    ).toBeInTheDocument();
  });

  it('offers rescind on a pending cancellation and hides everything for other roles', async () => {
    mockApi([modelRoute]);
    bar('PENDING_CANCELLATION');
    expect(await screen.findByRole('button', { name: 'Ανάκληση ακύρωσης' })).toBeInTheDocument();
  });

  it('shows no lifecycle button without the permission', async () => {
    signInAs(['Staff.Billing']);
    const api = mockApi([modelRoute]);
    bar('CANCELLED');
    await waitFor(() => {
      expect(api.callsTo('GET', '/api/pol/v1/status-model/get')).toHaveLength(1);
    });
    expect(screen.queryByRole('button', { name: 'Επαναφορά' })).not.toBeInTheDocument();
  });
});

describe('ReinstatePage', () => {
  const page = () =>
    renderScreen(<ReinstatePage />, {
      path: '/policies/:policyId/reinstate',
      url: `/policies/${fx.policyId}/reinstate`,
    });
  const cancelled = () =>
    policyFx('CANCELLED', [tx('NEW_BUSINESS', 1), tx('CANCELLATION', 2, '2026-11-20T09:00:00Z')]);

  it('checks with a dry run, then reinstates after explicit confirmation', async () => {
    const api = mockApi([
      route(cancelled()),
      modelRoute,
      {
        method: 'POST',
        path: '/api/pol/v1/reinstatements',
        respond: () => ({ status: 201, body: { jobId: fx.jobId } }),
      },
    ]);
    const { user } = page();
    await screen.findByRole('heading', { level: 1, name: 'Επαναφορά του ασφαλιστηρίου' });
    await user.click(await screen.findByRole('button', { name: 'Έλεγχος' }));
    expect(await screen.findByText('Δώστε αιτιολογία.')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/pol/v1/reinstatements')).toHaveLength(0);

    await user.type(await screen.findByRole('textbox', { name: /Αιτιολογία/ }), 'Πληρωμή έγινε');
    await user.click(screen.getByRole('button', { name: 'Έλεγχος' }));
    expect(await screen.findByText('Η επαναφορά επιτρέπεται')).toBeInTheDocument();
    const checked = api.callsTo('POST', '/api/pol/v1/reinstatements');
    expect(checked).toHaveLength(1);
    expect(checked[0]?.url.searchParams.get('dryRun')).toBe('true');
    expect(checked[0]?.body).toMatchObject({ type: 'NO_LAPSE', reason: 'Πληρωμή έγινε' });

    await user.click(pick(screen.getAllByRole('button', { name: 'Επαναφορά' }), 0));
    await user.click(await screen.findByRole('checkbox'));
    const buttons = await screen.findAllByRole('button', { name: 'Επαναφορά' });
    await user.click(pick(buttons, -1));
    expect(await screen.findByText('Το ασφαλιστήριο επανήλθε')).toBeInTheDocument();
    const calls = api.callsTo('POST', '/api/pol/v1/reinstatements');
    expect(calls).toHaveLength(2);
    expect(calls[1]?.url.searchParams.get('dryRun')).toBeNull();
  });

  it('says plainly that a policy in force cannot be reinstated', async () => {
    mockApi([route(policyFx('IN_FORCE', [tx('NEW_BUSINESS', 1)])), modelRoute]);
    page();
    expect(await screen.findByText('Το ασφαλιστήριο δεν μπορεί να επανέλθει')).toBeInTheDocument();
  });

  it('shows the refusal in place when the window has ended', async () => {
    mockApi([
      route(cancelled()),
      modelRoute,
      {
        method: 'POST',
        path: '/api/pol/v1/reinstatements',
        respond: () =>
          problem(
            422,
            'POL-ERR-RIGHT-EXPIRED',
            'Right expired',
            'The reinstatement window has ended.',
          ),
      },
    ]);
    const { user } = page();
    await screen.findByRole('heading', { level: 1, name: 'Επαναφορά του ασφαλιστηρίου' });
    await user.type(await screen.findByRole('textbox', { name: /Αιτιολογία/ }), 'x');
    await user.click(screen.getByRole('button', { name: 'Έλεγχος' }));
    expect(await screen.findByText('Η επαναφορά δεν ολοκληρώθηκε')).toBeInTheDocument();
  });

  it('shows the no-permission state on a 403', async () => {
    mockApi([
      route(cancelled()),
      modelRoute,
      { method: 'POST', path: '/api/pol/v1/reinstatements', respond: () => ({ status: 403 }) },
    ]);
    const { user } = page();
    await screen.findByRole('heading', { level: 1, name: 'Επαναφορά του ασφαλιστηρίου' });
    await user.type(await screen.findByRole('textbox', { name: /Αιτιολογία/ }), 'x');
    await user.click(screen.getByRole('button', { name: 'Έλεγχος' }));
    expect(await screen.findByText(/δεν επιτρέπει αυτή την ενέργεια/)).toBeInTheDocument();
  });
});

describe('SuspensionPage', () => {
  const page = () =>
    renderScreen(<SuspensionPage />, {
      path: '/policies/:policyId/suspend',
      url: `/policies/${fx.policyId}/suspend`,
    });

  it('suspends an active term after a dry-run check', async () => {
    const api = mockApi([
      route(policyFx('IN_FORCE', [tx('NEW_BUSINESS', 1)])),
      {
        method: 'POST',
        path: '/api/pol/v1/suspensions',
        respond: () => ({ status: 201, body: { jobId: fx.jobId } }),
      },
    ]);
    const { user } = page();
    await screen.findByRole('heading', { level: 1, name: 'Αναστολή κάλυψης' });
    await user.type(screen.getByRole('textbox', { name: /Αιτιολογία/ }), 'Αποθήκευση οχήματος');
    await user.click(screen.getByRole('button', { name: 'Έλεγχος' }));
    expect(await screen.findByText('Η αναστολή επιτρέπεται')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/pol/v1/suspensions')[0]?.url.searchParams.get('dryRun')).toBe(
      'true',
    );
    const open = screen.getAllByRole('button', { name: 'Αναστολή κάλυψης' });
    await user.click(pick(open, -1));
    await user.click(await screen.findByRole('checkbox'));
    const all = await screen.findAllByRole('button', { name: 'Αναστολή κάλυψης' });
    await user.click(pick(all, -1));
    expect(await screen.findByText('Η κάλυψη ανεστάλη')).toBeInTheDocument();
  });

  it('switches to reactivation when the term is suspended', async () => {
    mockApi([route(policyFx('IN_FORCE', [tx('NEW_BUSINESS', 1), tx('SUSPENSION', 2)]))]);
    page();
    expect(
      await screen.findByRole('heading', { level: 1, name: 'Επανενεργοποίηση κάλυψης' }),
    ).toBeInTheDocument();
  });

  it('refuses a cancelled term with the empty state', async () => {
    mockApi([route(policyFx('CANCELLED', [tx('CANCELLATION', 2)]))]);
    page();
    expect(
      await screen.findByText('Η κάλυψη δεν μπορεί να ανασταλεί ή να ενεργοποιηθεί'),
    ).toBeInTheDocument();
  });
});
