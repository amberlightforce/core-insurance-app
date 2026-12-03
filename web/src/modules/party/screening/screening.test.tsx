import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import type { ScreeningCase } from './api';
import { ScreeningQueuePage } from './ScreeningQueuePage';

vi.setConfig({ testTimeout: 60_000 });

function signIn(id: string, roles = ['Staff.ComplianceOfficer']) {
  sessionStorage.setItem(
    'coreins.devSession',
    JSON.stringify({
      accessToken: 'test-token',
      expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id, name: id, roles, actorKey: `USER:dev:${id}` },
    }),
  );
}
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

const caseId = 'e0000000-1111-4222-8333-000000000001';
const sample = (over: Partial<ScreeningCase> = {}): ScreeningCase => ({
  caseId,
  caseNumber: 'SCR-2026-000001',
  status: 'OPEN',
  partyId: 'f0000000-1111-4222-8333-000000000001',
  subjectName: 'Ivan Petrov',
  country: 'RU',
  listVersions: ['EU-2026-11'],
  evidence: [
    {
      listName: 'EU consolidated',
      matchedName: 'Ivan Petrovich',
      score: 91,
      reason: 'Name and birth year',
    },
  ],
  callerRef: { module: 'BIL', type: 'Disbursement', id: 'x' },
  createdAt: '2026-11-02T09:00:00Z',
  ...over,
});

/** `byStatus` answers per status like the server: a case that left the filtered status is no longer listed. */
const queue = (items: ScreeningCase[], byStatus = false) => ({
  method: 'GET',
  path: '/api/pty/v1/screening/case-get',
  respond: (request: { url: URL }) => {
    const status = request.url.searchParams.get('status');
    return {
      body: {
        items: items.filter((c) => !byStatus || !status || c.status === status),
        nextCursor: null,
      },
    };
  },
});
const decide = (reply: ScreeningCase, onDecide?: () => void) => ({
  method: 'POST',
  path: '/api/pty/v1/screening/case-decide',
  respond: () => {
    onDecide?.();
    return { body: { case: reply } };
  },
});

const open = () =>
  renderScreen(<ScreeningQueuePage />, { path: '/parties/screening', url: '/parties/screening' });

async function pick(user: ReturnType<typeof open>['user'], number: string) {
  const row = await screen.findByRole('row', { name: new RegExp(number) });
  await user.click(row);
}

describe('ScreeningQueuePage', () => {
  it('lists open cases and shows the evidence of the chosen one', async () => {
    signIn('comp-1');
    const api = mockApi([queue([sample()])]);
    const { user } = open();
    await pick(user, 'SCR-2026-000001');
    expect(await screen.findByText('Ivan Petrovich')).toBeInTheDocument();
    expect(screen.getByText('Name and birth year')).toBeInTheDocument();
    expect(
      api.callsTo('GET', '/api/pty/v1/screening/case-get')[0]?.url.searchParams.get('status'),
    ).toBe('OPEN');
  });

  it('proposes a decision with a rationale and an idempotency key', async () => {
    signIn('comp-1');
    const items = [sample()];
    const proposed = sample({
      status: 'PENDING_APPROVAL',
      proposedDecision: 'CLEAR',
      proposedBy: 'USER:dev:comp-1',
      proposalComment: 'Different birth date',
    });
    const api = mockApi([
      queue(items, true),
      decide(proposed, () => {
        items[0] = proposed;
      }),
    ]);
    const { user } = open();
    await pick(user, 'SCR-2026-000001');
    await user.click(await screen.findByRole('button', { name: 'Πρόταση απόφασης' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Πρόταση' }));
    expect(await within(dialog).findByText('Επιλέξτε απόφαση')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: /Απόφαση/ }));
    await user.click(await screen.findByRole('option', { name: /Εκκαθάριση/ }));
    await user.type(
      within(dialog).getByRole('textbox', { name: /Αιτιολογία/ }),
      'Different birth date',
    );
    await user.click(within(dialog).getByRole('button', { name: 'Πρόταση' }));
    await waitFor(() => {
      const call = api.callsTo('POST', '/api/pty/v1/screening/case-decide')[0];
      expect(call?.body).toEqual({
        caseId,
        action: 'PROPOSE',
        decision: 'CLEAR',
        comment: 'Different birth date',
      });
      expect(call?.headers.get('Idempotency-Key')).toBeTruthy();
    });
    // The detail stays on screen with the new state although the Open filter no longer lists the case.
    expect(
      await screen.findByText('Εκκρεμεί έγκριση', { selector: 'span *, span' }),
    ).toBeInTheDocument();
  });

  it('separation of duties: the maker sees no approve or reject, only the note', async () => {
    signIn('comp-1');
    mockApi([
      queue([
        sample({
          status: 'PENDING_APPROVAL',
          proposedDecision: 'TRUE_MATCH',
          proposedBy: 'USER:dev:comp-1',
          proposalComment: 'Same passport',
        }),
      ]),
    ]);
    const { user } = open();
    await pick(user, 'SCR-2026-000001');
    expect(await screen.findByText('Εσείς προτείνατε αυτή την απόφαση')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Έγκριση' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Απόρριψη' })).toBeNull();
  });

  it('a second officer approves the proposal', async () => {
    signIn('comp-2');
    const items = [
      sample({
        status: 'PENDING_APPROVAL',
        proposedDecision: 'TRUE_MATCH',
        proposedBy: 'USER:dev:comp-1',
        proposalComment: 'Same passport',
      }),
    ];
    const decided = sample({
      status: 'TRUE_MATCH',
      decidedBy: 'USER:dev:comp-2',
      proposedDecision: 'TRUE_MATCH',
    });
    const api = mockApi([
      queue(items),
      decide(decided, () => {
        items[0] = decided;
      }),
    ]);
    const { user } = open();
    await pick(user, 'SCR-2026-000001');
    await user.click(await screen.findByRole('button', { name: 'Έγκριση' }));
    const dialog = await screen.findByRole('alertdialog');
    await user.click(within(dialog).getByRole('button', { name: 'Έγκριση απόφασης' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/pty/v1/screening/case-decide')[0]?.body).toEqual({
        caseId,
        action: 'APPROVE',
      });
    });
    expect(await screen.findByText('Το πρόσωπο έχει μπλοκαριστεί')).toBeInTheDocument();
  });

  it('a rejection needs a comment', async () => {
    signIn('comp-2');
    const api = mockApi([
      queue([
        sample({
          status: 'PENDING_APPROVAL',
          proposedDecision: 'CLEAR',
          proposedBy: 'USER:dev:comp-1',
        }),
      ]),
      decide(sample()),
    ]);
    const { user } = open();
    await pick(user, 'SCR-2026-000001');
    await user.click(await screen.findByRole('button', { name: 'Απόρριψη' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Απόρριψη πρότασης' }));
    expect(await within(dialog).findByText('Συμπληρώστε σχόλιο')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/pty/v1/screening/case-decide')).toHaveLength(0);
    await user.type(within(dialog).getByRole('textbox', { name: /Σχόλιο/ }), 'Needs ID check');
    await user.click(within(dialog).getByRole('button', { name: 'Απόρριψη πρότασης' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/pty/v1/screening/case-decide')[0]?.body).toEqual({
        caseId,
        action: 'REJECT',
        comment: 'Needs ID check',
      });
    });
  });

  it('shows the server refusal in the dialog', async () => {
    signIn('comp-2');
    mockApi([
      queue([
        sample({ status: 'PENDING_APPROVAL', proposedDecision: 'CLEAR', proposedBy: 'someone' }),
      ]),
      {
        method: 'POST',
        path: '/api/pty/v1/screening/case-decide',
        respond: () => problem(409, 'PLT-ERR-SELF-APPROVAL', 'Conflict', 'maker cannot approve'),
      },
    ]);
    const { user } = open();
    await pick(user, 'SCR-2026-000001');
    await user.click(await screen.findByRole('button', { name: 'Έγκριση' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Έγκριση απόφασης' }));
    expect(await screen.findByText('PLT-ERR-SELF-APPROVAL')).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('offers no decision on a closed case', async () => {
    signIn('comp-1');
    mockApi([
      queue([sample({ status: 'CLEARED', decidedBy: 'USER:dev:comp-2', decisionComment: 'ok' })]),
    ]);
    const { user } = open();
    await pick(user, 'SCR-2026-000001');
    expect(await screen.findByText('USER:dev:comp-2')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Πρόταση απόφασης' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Έγκριση' })).toBeNull();
  });
});
