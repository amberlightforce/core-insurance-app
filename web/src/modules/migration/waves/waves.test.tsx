import { screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { RequireRole } from '../../../auth/RequireRole';
import { migrationWaveRoles } from '../../../auth/roles';
import type { DevSession } from '../../../dev-auth/devAuth';
import { expectNoA11yViolations } from '../../../test/axe';
import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import type { Wave } from './api';
import { WavePage } from './WavePage';

vi.setConfig({ testTimeout: 60_000 });

const waveId = '22222222-2222-4222-8222-222222222222';

function signIn(roles: string[]) {
  const session: DevSession = {
    accessToken: 'test',
    expiresAt: '2099-01-01T00:00:00Z',
    user: { id: 'mig', name: 'mig', roles, actorKey: 'USER:dev:mig' },
  };
  sessionStorage.setItem('coreins.devSession', JSON.stringify(session));
}

function wave(over: Partial<Wave> = {}): Wave {
  return {
    waveId,
    name: 'W1.Q1-2027',
    status: 'PLANNED',
    source: 'GR1',
    snapshot: 'EXTRACT-1',
    objectType: 'Policy',
    termEndField: 'endDate',
    windowFrom: '2027-01-01',
    windowTo: '2027-03-31',
    scope: 'W1.Q1-2027',
    selectedCount: 3,
    counts: { PLANNED: 2, OFFERED: 0, CONVERTED: 0, EXCLUDED: 1, WITHDRAWN: 0, NOT_CONVERTED: 0 },
    equationHolds: true,
    batches: [],
    signoff: {
      scope: 'W1.Q1-2027',
      green: false,
      variances: [],
      waivedVariances: [],
      ready: false,
      blockers: ['NO_RUN', 'SIGNATORY_PENDING:finance'],
      signatories: [],
    },
    terms: [
      { legacyKey: 'POL-1', termEnd: '2027-01-10', state: 'PLANNED' },
      { legacyKey: 'POL-2', termEnd: '2027-01-12', state: 'PLANNED' },
      { legacyKey: 'POL-3', termEnd: '2027-02-01', state: 'EXCLUDED', reason: 'Deceased' },
    ],
    createdBy: 'USER:dev:mig',
    ...over,
  };
}

beforeEach(() => {
  signIn(['Staff.MigrationManager']);
});
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
  localStorage.clear();
});

const renderWave = () =>
  renderScreen(<WavePage />, {
    path: '/admin/migration/waves/:waveId',
    url: `/admin/migration/waves/${waveId}`,
  });

describe('migration waves', () => {
  it('shows the count equation and term states, and excludes a term with a reason', async () => {
    const api = mockApi([
      { method: 'GET', path: `/api/mig/v1/waves/${waveId}`, respond: () => ({ body: wave() }) },
      {
        method: 'GET',
        path: '/api/mig/v1/mapping/specs',
        respond: () => ({ body: { items: [] } }),
      },
      {
        method: 'POST',
        path: '/api/mig/v1/waves/adjust',
        respond: () => ({ body: wave() }),
      },
    ]);
    const { container, user } = renderWave();
    expect(await screen.findByText('Ισχύει')).toBeInTheDocument();
    expect(screen.getByText('POL-3')).toBeInTheDocument();
    expect(screen.getByText('Η υπογραφή δεν είναι έτοιμη')).toBeInTheDocument();
    await expectNoA11yViolations(container);

    await user.click(screen.getByRole('button', { name: 'Αλλαγή όρου POL-1' }));
    await user.click(await screen.findByRole('button', { name: 'Αποθήκευση αλλαγής' }));
    expect(await screen.findByText('Συμπληρώστε αιτιολογία.')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Αιτιολογία'), 'Πολιτικός ζήτησε αναμονή');
    await user.click(screen.getByRole('button', { name: 'Αποθήκευση αλλαγής' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/mig/v1/waves/adjust')).toHaveLength(1);
    });
    const call = api.callsTo('POST', '/api/mig/v1/waves/adjust')[0];
    expect(call?.body).toEqual({
      waveId,
      legacyKey: 'POL-1',
      action: 'EXCLUDE',
      reason: 'Πολιτικός ζήτησε αναμονή',
    });
    expect(call?.headers.get('Idempotency-Key')).toBeTruthy();
  });

  it('shows the server refusal when the wave cannot close', async () => {
    mockApi([
      {
        method: 'GET',
        path: `/api/mig/v1/waves/${waveId}`,
        respond: () => ({ body: wave({ equationHolds: false }) }),
      },
      {
        method: 'GET',
        path: '/api/mig/v1/mapping/specs',
        respond: () => ({ body: { items: [] } }),
      },
      {
        method: 'POST',
        path: '/api/mig/v1/waves/close',
        respond: () =>
          problem(409, 'MIG-ERR-WAVE-NOT-READY', 'Conflict', 'The wave sign-off is not ready.'),
      },
    ]);
    const { user } = renderWave();
    expect(await screen.findByText('Δεν ισχύει')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Κλείσιμο κύματος' }));
    await user.click(
      await screen.findByRole('button', { name: 'Κλείσιμο κύματος', description: '' }),
    );
    expect(await screen.findByText('MIG-ERR-WAVE-NOT-READY')).toBeInTheDocument();
  });

  it('is view-only for finance: no commands, no change buttons', async () => {
    signIn(['Staff.Finance']);
    mockApi([
      { method: 'GET', path: `/api/mig/v1/waves/${waveId}`, respond: () => ({ body: wave() }) },
      {
        method: 'GET',
        path: '/api/mig/v1/mapping/specs',
        respond: () => ({ body: { items: [] } }),
      },
    ]);
    renderWave();
    expect(await screen.findByText('Μόνο προβολή')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Δημιουργία δέσμης μετατροπής' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Αλλαγή όρου POL-1' })).toBeNull();
  });

  it('refuses roles outside the wave readers', () => {
    signIn(['Staff.Billing']);
    renderScreen(<RequireRole roles={migrationWaveRoles} />, {
      path: '/admin/migration/waves',
      url: '/admin/migration/waves',
    });
    expect(screen.getByText('Δεν έχετε δικαίωμα')).toBeInTheDocument();
  });
});
