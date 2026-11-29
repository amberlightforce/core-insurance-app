import { screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import type { DevSession } from '../../../dev-auth/devAuth';
import { CessionExceptionsPage } from './CessionExceptionsPage';
import { CessionsPage } from './CessionsPage';
import type { CessionItem, ExceptionItem } from './api';

vi.setConfig({ testTimeout: 60_000 });

function signIn(roles: string[]) {
  const session: DevSession = {
    accessToken: 'test',
    expiresAt: '2099-01-01T00:00:00Z',
    user: { id: 'riacct', name: 'riacct', roles, actorKey: 'USER:dev:riacct' },
  };
  sessionStorage.setItem('coreins.devSession', JSON.stringify(session));
}

beforeEach(() => {
  signIn(['Staff.ReinsuranceAccountant']);
});
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

const policy = '0190aaaa-0000-7000-8000-000000000001';
const exceptionId = '0190bbbb-0000-7000-8000-000000000002';
const cession: CessionItem = {
  intervals: {
    cessionId: '0190cccc-0000-7000-8000-000000000003',
    termId: '0190dddd-0000-7000-8000-000000000004',
    contractYear: 2026,
    setKey: null,
  },
  shares: {
    treatyId: '0190eeee-0000-7000-8000-000000000005',
    mode: 'QUOTA_SHARE',
    writtenPremium: '1000.00',
    target: '300.00',
  },
  deltas: { bookedBefore: '200.00', delta: '100.00', recordedAt: '2026-11-01T10:00:00Z' },
};
const openException = (status: 'OPEN' | 'RESOLVED' = 'OPEN'): ExceptionItem => ({
  exception: {
    exceptionId,
    termId: cession.intervals.termId,
    code: 'RI-CESSION-NO-TREATY',
    detail: 'No treaty covers MTPL',
    recordedAt: '2026-11-01T10:00:00Z',
    status,
    rerunCount: 0,
    ...(status === 'RESOLVED' ? { resolution: 'MANUAL', resolutionReason: 'Checked by hand' } : {}),
  },
  deltas: [],
});

describe('cessions by policy', () => {
  it('lists the cessions of a policy and shows the dry-run preview with its gaps', async () => {
    const api = mockApi([
      {
        method: 'GET',
        path: '/api/ri/v1/cessions/list-by-policy',
        respond: () => ({ body: { items: [cession], nextCursor: null } }),
      },
      {
        method: 'POST',
        path: '/api/ri/v1/cessions/preview',
        respond: () => ({
          body: {
            shares: [
              {
                termId: cession.intervals.termId,
                treatyId: cession.shares.treatyId,
                contractYear: 2026,
                sharePct: '30',
                writtenPremium: '1000.00',
                target: '300.00',
                booked: '200.00',
                delta: '100.00',
              },
            ],
            capacity: { cededTarget: '300.00', booked: '200.00', toBook: '100.00', treaties: 1 },
            gaps: [{ termId: null, coverageCode: 'GLASS', code: 'RI-NO-TREATY', detail: 'none' }],
          },
        }),
      },
    ]);
    const { user } = renderScreen(<CessionsPage />, {
      path: '/reinsurance/cessions',
      url: `/reinsurance/cessions?policy=${policy}`,
    });
    expect(await screen.findByText('0190cccc')).toBeInTheDocument();
    expect(api.calls[0]?.url.searchParams.get('policy')).toBe(policy);
    await user.click(screen.getByRole('button', { name: 'Προεπισκόπηση παραλαβής' }));
    expect(await screen.findByText('RI-NO-TREATY', { exact: false })).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/ri/v1/cessions/preview')[0]?.body).toEqual({
      riskDescription: { policyId: policy },
    });
  });

  it('refuses an invalid policy id without calling the API', async () => {
    const api = mockApi([]);
    const { user } = renderScreen(<CessionsPage />, {
      path: '/reinsurance/cessions',
      url: '/reinsurance/cessions',
    });
    await user.type(screen.getByLabelText(/Αναγνωριστικό ασφαλιστηρίου/), 'nope');
    await user.click(screen.getByRole('button', { name: 'Εμφάνιση εκχωρήσεων' }));
    expect(await screen.findByText(/έγκυρο αναγνωριστικό/)).toBeInTheDocument();
    expect(api.calls).toHaveLength(0);
  });

  it('reruns a policy as a dry run first and then for real, with a required reason', async () => {
    const api = mockApi([
      {
        method: 'GET',
        path: '/api/ri/v1/cessions/list-by-policy',
        respond: () => ({ body: { items: [cession], nextCursor: null } }),
      },
      {
        method: 'POST',
        path: '/api/ri/v1/cessions/rerun',
        respond: () => ({ body: { preview: [], runId: '0190ffff-0000-7000-8000-000000000009' } }),
      },
    ]);
    const { user } = renderScreen(<CessionsPage />, {
      path: '/reinsurance/cessions',
      url: `/reinsurance/cessions?policy=${policy}`,
    });
    await user.click(await screen.findByRole('button', { name: 'Επανεκτέλεση εκχώρησης' }));
    await user.click(screen.getByRole('button', { name: 'Δοκιμαστική εκτέλεση' }));
    expect(await screen.findByText('Δώστε αιτιολογία.')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/ri/v1/cessions/rerun')).toHaveLength(0);
    await user.type(screen.getByLabelText(/Αιτιολογία/), 'Late endorsement');
    await user.click(screen.getByRole('button', { name: 'Δοκιμαστική εκτέλεση' }));
    await screen.findByText('Αποτέλεσμα δοκιμαστικής εκτέλεσης');
    const dry = api.callsTo('POST', '/api/ri/v1/cessions/rerun')[0];
    expect(dry?.url.searchParams.get('dryRun')).toBe('true');
    expect(dry?.body).toEqual({ scope: { policyId: policy }, reason: 'Late endorsement' });
    await user.click(screen.getByRole('checkbox', { name: /Δοκιμαστική εκτέλεση/ }));
    await user.click(screen.getByRole('button', { name: 'Επανεκτέλεση' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/ri/v1/cessions/rerun')).toHaveLength(2);
    });
    expect(
      api.callsTo('POST', '/api/ri/v1/cessions/rerun')[1]?.url.searchParams.has('dryRun'),
    ).toBe(false);
  });
});

describe('cession exceptions', () => {
  it('reruns an exception: a dry run first, then the real rerun that resolves it', async () => {
    let status: 'OPEN' | 'RESOLVED' = 'OPEN';
    const api = mockApi([
      {
        method: 'GET',
        path: '/api/ri/v1/cession-exceptions',
        respond: () => ({ body: { items: [openException(status)], nextCursor: null } }),
      },
      {
        method: 'POST',
        path: '/api/ri/v1/cession-exceptions/rerun',
        respond: (request) => {
          const dry = request.url.searchParams.get('dryRun') === 'true';
          if (!dry) status = 'RESOLVED';
          return { body: { exception: openException('RESOLVED').exception, deltas: [] } };
        },
      },
    ]);
    const { user } = renderScreen(<CessionExceptionsPage />, {
      path: '/reinsurance/cession-exceptions',
      url: '/reinsurance/cession-exceptions',
    });
    await user.click(await screen.findByText('RI-CESSION-NO-TREATY'));
    await user.click(await screen.findByRole('button', { name: 'Επανεκτέλεση' }));
    await user.click(screen.getByRole('button', { name: 'Δοκιμαστική εκτέλεση' }));
    await screen.findByText('Αποτέλεσμα δοκιμαστικής εκτέλεσης');
    expect(api.callsTo('POST', '/api/ri/v1/cession-exceptions/rerun')[0]?.body).toEqual({
      filters: { exceptionId },
      action: { kind: 'RERUN' },
    });
    await user.click(screen.getByRole('checkbox', { name: /Δοκιμαστική εκτέλεση/ }));
    await user.click(screen.getByRole('button', { name: 'Επανεκτέλεση' }));
    await waitFor(() => {
      expect(api.callsTo('GET', '/api/ri/v1/cession-exceptions').length).toBeGreaterThan(1);
    });
    expect(await screen.findByText(/Αιτιολογία: Checked by hand/)).toBeInTheDocument();
  });

  it('needs a reason to resolve and shows the server refusal in the dialog', async () => {
    const api = mockApi([
      {
        method: 'GET',
        path: '/api/ri/v1/cession-exceptions',
        respond: () => ({ body: { items: [openException()], nextCursor: null } }),
      },
      {
        method: 'POST',
        path: '/api/ri/v1/cession-exceptions/resolve',
        respond: () =>
          problem(409, 'RI-ERR-STATE', 'Already resolved', 'The exception is already resolved.'),
      },
    ]);
    const { user } = renderScreen(<CessionExceptionsPage />, {
      path: '/reinsurance/cession-exceptions',
      url: '/reinsurance/cession-exceptions',
    });
    await user.click(await screen.findByText('RI-CESSION-NO-TREATY'));
    await user.click(await screen.findByRole('button', { name: 'Επίλυση' }));
    await user.click(screen.getByRole('checkbox', { name: /Δοκιμαστική εκτέλεση/ }));
    await user.click(screen.getByRole('button', { name: 'Επίλυση', hidden: false }));
    expect(await screen.findByText('Δώστε αιτιολογία.')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/ri/v1/cession-exceptions/resolve')).toHaveLength(0);
    await user.type(screen.getByLabelText(/Αιτιολογία/), 'Checked by hand');
    await user.click(screen.getByRole('button', { name: 'Επίλυση' }));
    expect(await screen.findByText('The exception is already resolved.')).toBeInTheDocument();
  });

  it('hides the actions from a reinsurance role that may only read', async () => {
    sessionStorage.clear();
    signIn(['Staff.RecoverySpecialist']);
    mockApi([
      {
        method: 'GET',
        path: '/api/ri/v1/cession-exceptions',
        respond: () => ({ body: { items: [openException()], nextCursor: null } }),
      },
    ]);
    const { user } = renderScreen(<CessionExceptionsPage />, {
      path: '/reinsurance/cession-exceptions',
      url: '/reinsurance/cession-exceptions',
    });
    await user.click(await screen.findByText('RI-CESSION-NO-TREATY'));
    expect(await screen.findByText(/Εξαίρεση RI-CESSION-NO-TREATY/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Ανάθεση' })).toBeNull();
  });
});
