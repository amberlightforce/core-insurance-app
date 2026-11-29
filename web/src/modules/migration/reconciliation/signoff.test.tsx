import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { DevSession } from '../../../dev-auth/devAuth';
import { expectNoA11yViolations } from '../../../test/axe';
import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import { CutoverPage } from '../cutover/CutoverPage';
import { formatDuration } from '../cutover/format';
import type { CutoverPlan } from '../cutover/api';
import type { ReconReport, SignoffStatus } from './api';
import { ReconciliationPage } from './ReconciliationPage';
import { parseTotals } from './totals';
import { SignoffPage } from './SignoffPage';

vi.setConfig({ testTimeout: 60_000 });

const runId = '33333333-3333-4333-8333-333333333333';
const signoffId = '44444444-4444-4444-8444-444444444444';
const planId = '55555555-5555-4555-8555-555555555555';
const batchId = '66666666-6666-4666-8666-666666666666';

function signIn(roles: string[]) {
  const session: DevSession = {
    accessToken: 'test',
    expiresAt: '2099-01-01T00:00:00Z',
    user: { id: 'u', name: 'u', roles, actorKey: 'USER:dev:u' },
  };
  sessionStorage.setItem('coreins.devSession', JSON.stringify(session));
}

const key = 'BIL/Receivable//EUR';
const report: ReconReport = {
  runId,
  scope: 'default',
  runAt: '2027-01-05T10:00:00Z',
  green: false,
  matched: 1,
  varianceCount: 1,
  variances: [key],
  results: [
    {
      module: 'BIL',
      objectType: 'Receivable',
      key: '',
      currency: 'EUR',
      legacyCount: 10,
      coreCount: 10,
      legacyAmount: '100.01',
      coreAmount: '100.00',
      countVariance: 0,
      amountVariance: '0.01',
      status: 'VARIANCE',
    },
    {
      module: 'FIN',
      objectType: 'Balance',
      key: '1000',
      currency: 'EUR',
      legacyCount: 1,
      coreCount: 1,
      legacyAmount: '5.00',
      coreAmount: '5.00',
      countVariance: 0,
      amountVariance: '0.00',
      status: 'MATCH',
    },
  ],
};

function status(over: Partial<SignoffStatus> = {}): SignoffStatus {
  return {
    signoffId,
    scope: 'default',
    runId,
    latestRunId: runId,
    green: true,
    variances: [],
    waivedVariances: [],
    requestedBy: 'USER:dev:lead',
    ready: false,
    blockers: ['SIGNATORY_PENDING:FINANCE_CONTROLLER'],
    signatories: [
      { signatory: 'FINANCE_CONTROLLER', status: 'PENDING' },
      { signatory: 'COMPLIANCE_OFFICER', status: 'APPROVED', decidedBy: 'USER:dev:co' },
      { signatory: 'MIGRATION_LEAD', status: 'APPROVED', decidedBy: 'USER:dev:lead' },
    ],
    ...over,
  };
}

function plan(over: Partial<CutoverPlan> = {}): CutoverPlan {
  return {
    planId,
    name: 'Rehearsal 1',
    kind: 'REHEARSAL',
    scope: 'default',
    status: 'IN_PROGRESS',
    totalDurationMs: 1500,
    rollback: [],
    createdBy: 'USER:dev:lead',
    steps: [
      { seq: 1, kind: 'GO_NO_GO', status: 'DONE', result: 'GO', durationMs: 20 },
      { seq: 2, kind: 'BATCH_RUN', status: 'DONE', batchId, durationMs: 1480 },
    ],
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

describe('migration reconciliation', () => {
  it('lists variances and waives one with a reason', async () => {
    const api = mockApi([
      {
        method: 'GET',
        path: '/api/mig/v1/reconciliation/results',
        respond: () => ({ body: report }),
      },
      {
        method: 'GET',
        path: '/api/mig/v1/signoff/status',
        respond: () => ({ body: status({ green: false, variances: [key] }) }),
      },
      { method: 'POST', path: '/api/mig/v1/signoff/waive', respond: () => ({ body: {} }) },
    ]);
    const { container, user } = renderScreen(<ReconciliationPage />, {
      path: '/admin/migration/reconciliation',
      url: '/admin/migration/reconciliation',
    });
    expect(await screen.findByText('100.01 / 100.00')).toBeInTheDocument();
    await expectNoA11yViolations(container);
    await user.click(screen.getByRole('button', { name: `Εξαίρεση ${key}` }));
    await user.click(await screen.findByRole('button', { name: 'Εξαίρεση', description: '' }));
    expect(await screen.findByText('Δώστε αιτιολόγηση.')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Αιτιολόγηση'), 'Στρογγυλοποίηση');
    await user.click(screen.getByRole('button', { name: 'Εξαίρεση', description: '' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/mig/v1/signoff/waive')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/mig/v1/signoff/waive')[0]?.body).toEqual({
      runId,
      varianceKeys: [key],
      reason: 'Στρογγυλοποίηση',
    });
  });

  it('parses control totals strictly', () => {
    expect(
      parseTotals('[{"module":"BIL","objectType":"R","currency":"EUR","count":1,"amount":1.5}]'),
    ).toEqual([{ module: 'BIL', objectType: 'R', currency: 'EUR', count: 1, amount: '1.5' }]);
    expect(parseTotals('{}')).toBeNull();
    expect(parseTotals('not json')).toBeNull();
  });
});

describe('migration sign-off', () => {
  it('shows the blocked state with the pending signatory', async () => {
    mockApi([
      { method: 'GET', path: '/api/mig/v1/signoff/status', respond: () => ({ body: status() }) },
    ]);
    const { container } = renderScreen(<SignoffPage />, {
      path: '/admin/migration/signoff',
      url: '/admin/migration/signoff',
    });
    expect(await screen.findByText('Το κύμα δεν μπορεί να κλείσει ακόμη')).toBeInTheDocument();
    expect(screen.getByText('Αναμένεται: Οικονομικός υπεύθυνος.')).toBeInTheDocument();
    await expectNoA11yViolations(container);
  });

  it('shows the separation-of-duties refusal in the dialog', async () => {
    signIn(['Staff.Finance']);
    mockApi([
      { method: 'GET', path: '/api/mig/v1/signoff/status', respond: () => ({ body: status() }) },
      {
        method: 'POST',
        path: '/api/mig/v1/signoff/approve',
        respond: () =>
          problem(
            403,
            'MIG-ERR-SIGNOFF-SOD',
            'Forbidden',
            'The person who ran the reconciliation or loaded its totals cannot sign off.',
          ),
      },
    ]);
    const { user } = renderScreen(<SignoffPage />, {
      path: '/admin/migration/signoff',
      url: '/admin/migration/signoff',
    });
    await user.click(
      await screen.findByRole('button', { name: 'Έγκριση ως Οικονομικός υπεύθυνος' }),
    );
    await user.click(
      within(await screen.findByRole('dialog')).getByRole('button', { name: 'Έγκριση' }),
    );
    expect(await screen.findByText('MIG-ERR-SIGNOFF-SOD')).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });
});

describe('migration cut-over', () => {
  const renderPlan = () =>
    renderScreen(<CutoverPage />, {
      path: '/admin/migration/cutover/:planId',
      url: `/admin/migration/cutover/${planId}`,
    });

  it('formats durations', () => {
    expect(formatDuration(null)).toBe('—');
    expect(formatDuration(250)).toBe('250 ms');
    expect(formatDuration(1500)).toBe('1.5 s');
  });

  it('keeps rollback disabled until a dry run was done, then asks for confirmation', async () => {
    let previewed = false;
    const api = mockApi([
      {
        method: 'GET',
        path: `/api/mig/v1/cutover/${planId}`,
        respond: () => ({ body: plan() }),
      },
      {
        method: 'POST',
        path: '/api/mig/v1/cutover/rollback',
        respond: (req) => {
          const dry = (req.body as { dryRun: boolean }).dryRun;
          if (dry) previewed = true;
          return {
            body: plan({
              ...(previewed ? { rollbackPreviewedAt: '2027-01-05T10:05:00Z' } : {}),
              rollback: [
                { batchId, status: 'REVERSED', reversed: 3, blocked: 0, routingRestored: 3 },
              ],
            }),
          };
        },
      },
    ]);
    const { container, user } = renderPlan();
    expect(await screen.findByText('Δοκιμαστική επαναφορά')).toBeInTheDocument();
    await expectNoA11yViolations(container);
    expect(screen.getByRole('button', { name: 'Επαναφορά' })).toBeDisabled();

    await user.click(screen.getByRole('button', { name: 'Δοκιμαστική επαναφορά' }));
    await user.click(await screen.findByRole('button', { name: 'Δοκιμαστική εκτέλεση' }));
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Επαναφορά' })).toBeEnabled();
    });
    expect(await screen.findByText('Αποτέλεσμα δοκιμής (δεν άλλαξε τίποτα)')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Επαναφορά' }));
    expect(await screen.findByText('Επαναφορά του Rehearsal 1;')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Επαναφορά τώρα' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/mig/v1/cutover/rollback')).toHaveLength(2);
    });
    expect(api.callsTo('POST', '/api/mig/v1/cutover/rollback')[1]?.body).toEqual({
      planId,
      dryRun: false,
    });
  });

  it('shows the server refusal when a step starts out of order', async () => {
    mockApi([
      {
        method: 'GET',
        path: `/api/mig/v1/cutover/${planId}`,
        respond: () => ({
          body: plan({
            status: 'PLANNED',
            steps: [{ seq: 1, kind: 'GO_NO_GO', status: 'PENDING' }],
          }),
        }),
      },
      {
        method: 'POST',
        path: '/api/mig/v1/cutover/start-step',
        respond: () =>
          problem(409, 'MIG-ERR-BATCH-STATE', 'Conflict', 'Step 1 cannot start right now.'),
      },
    ]);
    const { user } = renderPlan();
    await user.click(await screen.findByRole('button', { name: 'Έναρξη βήματος' }));
    expect(await screen.findByText('MIG-ERR-BATCH-STATE')).toBeInTheDocument();
  });
});
