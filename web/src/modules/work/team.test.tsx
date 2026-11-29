import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import i18n from '../../i18n';
import { mockApi, renderScreen } from '../../test/mockApi';
import { TeamView } from './TeamView';

vi.setConfig({ testTimeout: 60_000 });

beforeEach(async () => {
  await i18n.changeLanguage('el');
  sessionStorage.setItem(
    'coreins.devSession',
    JSON.stringify({
      accessToken: 'test-token',
      expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id: 'dev', name: 'Dev', roles: ['Staff.UnderwritingManager'] },
    }),
  );
});

afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

const task = (id: string, over: Record<string, unknown> = {}) => ({
  id,
  number: `ACT-${id}`,
  patternCode: 'WRK-POL-NONPAY-PSR-EXCEPTION',
  title: 'T',
  category: 'REVIEW',
  priority: 'NORMAL',
  state: 'OPEN',
  primaryObject: { module: 'POL', type: 'Policy', id: 'p' },
  secondaryObjects: [],
  assignee: { type: 'USER', id: 'uma' },
  queueCode: 'PSR',
  queueId: 'q',
  targetAt: '2026-10-21T09:00:00Z',
  slaBreached: false,
  createdAt: '2026-10-20T09:00:00Z',
  createdBy: 'system',
  recordVersion: 1,
  assignedToMe: false,
  claimableByMe: false,
  ...over,
});

const summary = {
  counts: {
    asOf: '2026-10-21T09:00:00Z',
    totals: { open: 5, dueToday: 2, breached: 1, unassigned: 1 },
    queues: [
      {
        queueCode: 'PSR',
        title: 'PSR',
        open: 5,
        dueToday: 2,
        breached: 1,
        unassigned: 1,
        assignees: [
          { userId: 'uma', open: 3, breached: 1 },
          { userId: 'bob', open: 1, breached: 0 },
        ],
      },
    ],
  },
};

const bulk = (dry: boolean) => ({
  body: {
    results: {
      requested: 2,
      reassigned: dry ? 2 : 1,
      failed: dry ? 0 : 1,
      results: [
        { id: 'a', outcome: 'REASSIGNED', assignee: { type: 'USER', id: 'bob' } },
        dry
          ? { id: 'b', outcome: 'REASSIGNED', assignee: { type: 'USER', id: 'bob' } }
          : { id: 'b', outcome: 'FAILED', code: 'X', detail: 'Not eligible' },
      ],
    },
  },
});

describe('Supervisor team view', () => {
  it('shows counts and workload per assignee, filters the breached lane, and previews then applies a bulk reassign', async () => {
    const api = mockApi([
      { method: 'GET', path: '/api/wrk/v1/teams/summary', respond: () => ({ body: summary }) },
      {
        method: 'GET',
        path: '/api/wrk/v1/activities',
        respond: () => ({
          body: {
            items: [{ activity: task('a') }, { activity: task('b', { slaBreached: true }) }].map(
              (x) => x,
            ),
            nextCursor: null,
          },
        }),
      },
      {
        method: 'POST',
        path: '/api/wrk/v1/activities/bulk-reassign',
        respond: ({ url }) => bulk(url.searchParams.get('dryRun') === 'true'),
      },
    ]);
    const { user } = renderScreen(<TeamView />, { path: '/work', url: '/work' });

    const lane = await screen.findByTestId('team-lane');
    expect(within(lane).getByText('uma')).toBeInTheDocument();
    expect(within(lane).getByRole('img', { name: '3 ανοικτές, 1 εκτός SLA' })).toBeInTheDocument();

    await user.click(await screen.findByRole('radio', { name: 'Εκτός SLA' }));
    await waitFor(() => {
      expect(
        api
          .callsTo('GET', '/api/wrk/v1/activities')
          .some((c) => (c.url.searchParams.get('filters') ?? '').includes('overdue:true')),
      ).toBe(true);
    });

    const rows = await screen.findAllByTestId('team-task');
    for (const row of rows) await user.click(within(row).getByRole('checkbox'));
    await user.click(screen.getByRole('button', { name: /Επανανάθεση 2 εργασιών/ }));

    const dialog = await screen.findByRole('dialog');
    // A reason is required before anything is sent.
    await user.click(within(dialog).getByRole('button', { name: 'Προεπισκόπηση' }));
    expect(api.callsTo('POST', '/api/wrk/v1/activities/bulk-reassign')).toHaveLength(0);

    await user.click(within(dialog).getByRole('button', { name: /Χρήστης/ }));
    await user.click(await screen.findByRole('option', { name: 'bob' }));
    await user.type(within(dialog).getByRole('textbox', { name: /Αιτιολογία/ }), 'rebalance');
    await user.click(within(dialog).getByRole('button', { name: 'Προεπισκόπηση' }));

    await within(dialog).findByText(/Προεπισκόπηση: 2 θα μεταφερθούν/);
    const dry = api.callsTo('POST', '/api/wrk/v1/activities/bulk-reassign');
    expect(dry).toHaveLength(1);
    expect(dry[0]?.url.searchParams.get('dryRun')).toBe('true');
    expect(dry[0]?.body).toMatchObject({
      selection: { ids: ['a', 'b'] },
      target: { type: 'USER', id: 'bob' },
      reason: 'rebalance',
    });

    await user.click(within(dialog).getByRole('button', { name: /Εφαρμογή σε 2 εργασίες/ }));
    await within(dialog).findByText(/1 επανατέθηκαν, 1 απέτυχαν/);
    const real = api.callsTo('POST', '/api/wrk/v1/activities/bulk-reassign');
    expect(real).toHaveLength(2);
    expect(real[1]?.url.searchParams.get('dryRun')).toBeNull();
    expect(within(dialog).getByText('Not eligible')).toBeInTheDocument();
  });

  it('simulates the assignment rules when reassigning by rules', async () => {
    const api = mockApi([
      { method: 'GET', path: '/api/wrk/v1/teams/summary', respond: () => ({ body: summary }) },
      {
        method: 'GET',
        path: '/api/wrk/v1/activities',
        respond: () => ({ body: { items: [{ activity: task('a') }], nextCursor: null } }),
      },
      {
        method: 'POST',
        path: '/api/wrk/v1/assignments/simulate',
        respond: () => ({
          body: {
            target: { type: 'USER', id: 'bob' },
            rulePath: [{ rule: 'LEAST_LOADED', outcome: 'bob' }],
            rejectedCandidates: [{ userId: 'eve', reason: 'ABSENT' }],
          },
        }),
      },
    ]);
    const { user } = renderScreen(<TeamView />, { path: '/work', url: '/work' });
    const row = await screen.findByTestId('team-task');
    await user.click(within(row).getByRole('checkbox'));
    await user.click(screen.getByRole('button', { name: /Επανανάθεση 1 εργασίας/ }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('radio', { name: 'Βάσει κανόνων' }));
    await within(dialog).findByText(/Προορισμός: bob/);
    expect(within(dialog).getByText(/LEAST_LOADED: bob/)).toBeInTheDocument();
    expect(within(dialog).getByText(/eve \(ABSENT\)/)).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/wrk/v1/assignments/simulate')[0]?.body).toEqual({
      draftActivity: { patternCode: 'WRK-POL-NONPAY-PSR-EXCEPTION' },
    });
  });
});
