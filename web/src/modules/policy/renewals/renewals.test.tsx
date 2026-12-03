import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';

import { RequireRole } from '../../../auth/RequireRole';
import { renewalRoles } from '../../../auth/roles';
import i18n from '../../../i18n';
import { expectNoA11yViolations } from '../../../test/axe';
import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import type { RenewalRun, RenewalRunItem } from './api';
import { RenewalRunsPage } from './RenewalRunsPage';

const session = vi.hoisted(() => ({
  user: { id: 'uwsenior', name: 'Synthetic manager', roles: ['Staff.UnderwritingManager'] },
}));
vi.mock('../../../dev-auth/devAuth', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../../dev-auth/devAuth')>()),
  useDevSession: () => ({ user: session.user }),
}));
vi.setConfig({ testTimeout: 60_000 });

beforeEach(async () => {
  session.user.roles = ['Staff.UnderwritingManager'];
  await i18n.changeLanguage('en');
});
afterEach(() => {
  vi.unstubAllGlobals();
});

const runId = '018f8000-0000-7000-8000-0000000000a1';
const item = (n: number, over: Partial<RenewalRunItem> = {}): RenewalRunItem => ({
  itemId: `018f8000-0000-7000-8000-00000000010${String(n)}`,
  seq: n,
  termId: `018f8000-0000-7000-8000-00000000020${String(n)}`,
  policyId: `018f8000-0000-7000-8000-00000000030${String(n)}`,
  outcome: 'PENDING',
  attempts: 0,
  updatedAt: '2026-12-01T08:00:00Z',
  ...over,
});
const counts = (over: Record<string, number> = {}) => ({
  PENDING: 0,
  CREATED: 0,
  WOULD_CREATE: 0,
  SKIPPED_NON_RENEWED: 0,
  SKIPPED_VULNERABLE: 0,
  SKIPPED_EXISTING: 0,
  FAILED: 0,
  ...over,
});
const run = (over: Partial<RenewalRun> = {}): RenewalRun => ({
  runId,
  status: 'RUNNING',
  dryRun: false,
  windowDays: 45,
  total: 3,
  counts: counts({ PENDING: 3 }),
  items: [item(1), item(2), item(3)],
  requestedBy: 'USER:dev:uwsenior',
  createdAt: '2026-12-01T08:00:00Z',
  ...over,
});
const summary = (r: RenewalRun) => ({ ...r, items: [] });

const listRoute = (runs: RenewalRun[]) => ({
  method: 'GET',
  path: '/api/pol/v1/renewal-runs',
  respond: () => ({ body: { items: runs.map(summary) } }),
});
const getRoute = (respond: () => RenewalRun) => ({
  method: 'GET',
  path: `/api/pol/v1/renewal-runs/${runId}`,
  respond: () => ({ body: respond() }),
});
const page = () =>
  renderScreen(<RenewalRunsPage />, { path: '/policies/renewals', url: '/policies/renewals' });

it('polls a running run until the worker has finished it', async () => {
  let reads = 0;
  const api = mockApi([
    listRoute([run()]),
    getRoute(() => {
      reads += 1;
      return reads === 1
        ? run()
        : run({
            status: 'COMPLETED',
            counts: counts({ CREATED: 3 }),
            items: [1, 2, 3].map((n) => item(n, { outcome: 'CREATED', attempts: 1 })),
          });
    }),
  ]);
  const { container } = page();
  expect(
    await screen.findByRole('heading', { level: 1, name: 'Renewal runs' }),
  ).toBeInTheDocument();
  expect(await screen.findByText(/The worker is processing this run/)).toBeInTheDocument();
  expect(screen.getByRole('progressbar', { name: /Terms handled/ })).toBeInTheDocument();
  await expectNoA11yViolations(container);

  await waitFor(
    () => expect(screen.queryByText(/The worker is processing/)).not.toBeInTheDocument(),
    {
      timeout: 10_000,
    },
  );
  expect(screen.getAllByText('Completed').length).toBeGreaterThan(0);
  expect(api.callsTo('GET', `/api/pol/v1/renewal-runs/${runId}`).length).toBeGreaterThanOrEqual(2);
});

it('retries a failed item, then shows the run running again', async () => {
  let failed = true;
  const api = mockApi([
    listRoute([run({ status: 'COMPLETED_WITH_ERRORS' })]),
    getRoute(() =>
      failed
        ? run({
            status: 'COMPLETED_WITH_ERRORS',
            counts: counts({ CREATED: 2, FAILED: 1 }),
            items: [
              item(3, {
                outcome: 'FAILED',
                errorCode: 'POL-ERR-PRODUCT-UNAVAILABLE',
                detail: 'Product not on sale',
                attempts: 1,
              }),
              item(1, { outcome: 'CREATED', attempts: 1 }),
              item(2, { outcome: 'CREATED', attempts: 1 }),
            ],
          })
        : run({ counts: counts({ CREATED: 2, PENDING: 1 }), items: [item(3)] }),
    ),
    {
      method: 'POST',
      path: '/api/pol/v1/renewal-runs/retry-item',
      respond: () => {
        failed = false;
        return {
          body: { run: run({ counts: counts({ CREATED: 2, PENDING: 1 }), items: [item(3)] }) },
        };
      },
    },
  ]);
  const { user } = page();
  expect(await screen.findByText(/POL-ERR-PRODUCT-UNAVAILABLE/)).toBeInTheDocument();
  // Failed terms come first (row 0 is the header).
  const firstRow = screen.getAllByRole('row').at(1) ?? document.body;
  expect(within(firstRow).getByText('Failed')).toBeInTheDocument();
  // Only the failed item offers a retry.
  expect(screen.getAllByRole('button', { name: 'Retry' })).toHaveLength(1);
  await user.click(screen.getByRole('button', { name: 'Retry' }));

  await waitFor(() => {
    expect(api.callsTo('POST', '/api/pol/v1/renewal-runs/retry-item')).toHaveLength(1);
  });
  const call = api.callsTo('POST', '/api/pol/v1/renewal-runs/retry-item')[0];
  expect(call?.body).toEqual({ runId, itemId: item(3).itemId });
  expect(call?.headers.get('Idempotency-Key')).toBeTruthy();
  expect(await screen.findByText(/The worker is processing this run/)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
});

it('starts a dry run with the chosen window and product, and pauses and resumes a run', async () => {
  let status: RenewalRun['status'] = 'RUNNING';
  const api = mockApi([
    listRoute([]),
    getRoute(() => run({ status })),
    {
      method: 'POST',
      path: '/api/pol/v1/renewal-runs/start',
      respond: (request) => {
        const body = request.body as { resumeRunId?: string };
        status = 'RUNNING';
        return { body: { run: run({ dryRun: !body.resumeRunId, status }) } };
      },
    },
    {
      method: 'POST',
      path: '/api/pol/v1/renewal-runs/pause',
      respond: () => {
        status = 'PAUSED';
        return { body: { run: run({ status }) } };
      },
    },
  ]);
  const { user } = page();
  expect(await screen.findByText('No run yet')).toBeInTheDocument();
  await user.type(screen.getByRole('textbox', { name: /Window \(days\)/ }), '30');
  await user.type(screen.getByRole('textbox', { name: /Product code/ }), 'MTPL');
  // Dry run is on by default: a live run needs an explicit switch.
  await user.click(screen.getByRole('button', { name: 'Start dry run' }));

  await waitFor(() => {
    expect(api.callsTo('POST', '/api/pol/v1/renewal-runs/start')).toHaveLength(1);
  });
  expect(api.callsTo('POST', '/api/pol/v1/renewal-runs/start')[0]?.body).toEqual({
    windowDays: 30,
    product: 'MTPL',
    dryRun: true,
  });

  await user.click(await screen.findByRole('button', { name: 'Pause run' }));
  expect(api.callsTo('POST', '/api/pol/v1/renewal-runs/pause')[0]?.body).toEqual({ runId });
  await user.click(await screen.findByRole('button', { name: 'Resume run' }));
  await waitFor(() => {
    expect(api.callsTo('POST', '/api/pol/v1/renewal-runs/start')).toHaveLength(2);
  });
  expect(api.callsTo('POST', '/api/pol/v1/renewal-runs/start')[1]?.body).toEqual({
    resumeRunId: runId,
  });
});

it('shows the server problem when a run is already active', async () => {
  mockApi([
    listRoute([]),
    {
      method: 'POST',
      path: '/api/pol/v1/renewal-runs/start',
      respond: () =>
        problem(
          409,
          'POL-ERR-RUN-ACTIVE',
          'A renewal run is already running',
          'Pause or finish it first.',
        ),
    },
  ]);
  const { user } = page();
  await user.click(await screen.findByRole('button', { name: 'Start dry run' }));
  expect(await screen.findByText('The run could not be started')).toBeInTheDocument();
});

it('refuses the console to roles other than the underwriting managers', async () => {
  session.user.roles = ['Staff.Underwriter'];
  const api = mockApi([]);
  renderScreen(<RequireRole roles={renewalRoles} />, {
    path: '/policies/renewals',
    url: '/policies/renewals',
  });
  await screen.findByText(/permission/i);
  expect(api.calls).toHaveLength(0);
});
