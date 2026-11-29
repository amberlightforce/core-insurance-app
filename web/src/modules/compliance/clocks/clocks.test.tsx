import { screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { DevSession } from '../../../dev-auth/devAuth';
import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import { ClockListPage } from './ClockListPage';
import { isUnconfirmed, type ClockInstance } from './api';

vi.setConfig({ testTimeout: 60_000 });

const day = 86_400_000;
const iso = (offset: number) => new Date(Date.now() + offset).toISOString();
const subject = (id: string) => ({ module: 'CLM' as const, type: 'CLAIM', id });

function signIn(roles: string[]) {
  const session: DevSession = {
    accessToken: 'test',
    expiresAt: '2099-01-01T00:00:00Z',
    user: { id: 'u', name: 'u', roles, actorKey: 'USER:dev:u' },
  };
  sessionStorage.setItem('coreins.devSession', JSON.stringify(session));
}

const running: ClockInstance = {
  instanceId: 'c1',
  clockCode: 'CMP_COMPLAINT_REPLY',
  subjectRef: subject('claim-1'),
  status: 'RUNNING',
  kind: 'DEADLINE',
  startedAt: iso(-10 * day),
  deadline: iso(20 * day),
  valueVersion: 1,
};
const late: ClockInstance = {
  ...running,
  instanceId: 'c2',
  clockCode: 'CLM_MTPL_OFFER',
  subjectRef: subject('claim-2'),
  deadline: iso(-3 * day),
};
const paused: ClockInstance = {
  ...running,
  instanceId: 'c3',
  clockCode: 'CMP_DSAR_RESPONSE',
  subjectRef: subject('claim-3'),
  status: 'PAUSED',
  pausedAt: iso(-day),
};
const met: ClockInstance = {
  ...running,
  instanceId: 'c4',
  clockCode: 'CMP_COMPLAINT_REPLY',
  subjectRef: subject('claim-4'),
  status: 'MET',
  closedAt: iso(-2 * day),
  outcome: 'Met',
};

const defs = {
  items: [
    {
      code: 'CMP_COMPLAINT_REPLY',
      kind: 'DEADLINE',
      duration: 'P50D',
      legalStatus: 'SECONDARY_SOURCE',
    },
    { code: 'CLM_MTPL_OFFER', kind: 'DEADLINE', duration: 'P3M', legalStatus: 'UNVERIFIED' },
    {
      code: 'CMP_DSAR_RESPONSE',
      kind: 'DEADLINE',
      duration: 'P1M',
      legalStatus: 'VERIFIED',
      extendable: true,
    },
  ],
};

function routes(extra: Parameters<typeof mockApi>[0] = [], all = [running, late, paused, met]) {
  return mockApi([
    ...extra,
    { method: 'GET', path: '/api/cmp/v1/clocks/query', respond: () => ({ body: { items: all } }) },
    { method: 'GET', path: '/api/cmp/v1/clock-defs', respond: () => ({ body: defs }) },
    {
      method: 'GET',
      path: /^\/api\/cmp\/v1\/clocks\/c\d$/,
      respond: (r) => ({
        body: { instances: [all.find((c) => r.url.pathname.endsWith(c.instanceId))] },
      }),
    },
  ]);
}

const render = () =>
  renderScreen(<ClockListPage />, { path: '/compliance/clocks', url: '/compliance/clocks' });

beforeEach(() => {
  signIn(['Staff.ComplianceOfficer']);
});
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

describe('Statutory clocks list', () => {
  it('shows the open clocks with legal status and flags the overdue one', async () => {
    routes();
    render();
    expect(await screen.findByText('CLM / CLAIM / claim-2')).toBeInTheDocument();
    expect(screen.getByText('CLM / CLAIM / claim-3')).toBeInTheDocument();
    // The met clock is closed: not in the default «open» view.
    expect(screen.queryByText('CLM / CLAIM / claim-4')).not.toBeInTheDocument();
    expect(await screen.findByText('Μη επαληθευμένο')).toBeInTheDocument();
    expect(screen.getByText(/ημέρες καθυστέρηση/)).toBeInTheDocument();
  });

  it('filters to the overdue clocks', async () => {
    routes();
    const { user } = render();
    await screen.findByText('CLM / CLAIM / claim-2');
    await user.click(screen.getByRole('button', { name: /Προβολή/ }));
    await user.click(await screen.findByRole('option', { name: 'Εκπρόθεσμες' }));
    expect(screen.getByText('CLM / CLAIM / claim-2')).toBeInTheDocument();
    expect(screen.queryByText('CLM / CLAIM / claim-3')).not.toBeInTheDocument();
  });

  it('treats unknown and pending legal values as unconfirmed', () => {
    expect(isUnconfirmed('UNVERIFIED')).toBe(true);
    expect(isUnconfirmed('PendingOpinion')).toBe(true);
    expect(isUnconfirmed(undefined)).toBe(true);
    expect(isUnconfirmed('VERIFIED')).toBe(false);
  });
});

describe('Clock drawer', () => {
  it('warns about an unverified clock and offers no commands to a non-admin', async () => {
    routes();
    const { user } = render();
    await user.click(await screen.findByText('CLM / CLAIM / claim-2'));
    const drawer = await screen.findByRole('dialog');
    expect(
      await within(drawer).findByText('Το νομικό καθεστώς δεν έχει επιβεβαιωθεί'),
    ).toBeInTheDocument();
    expect(within(drawer).queryByRole('button', { name: 'Παύση' })).not.toBeInTheDocument();
    expect(within(drawer).getByText(/περιορίζονται στους διαχειριστές/)).toBeInTheDocument();
  });

  it('pauses a running clock', async () => {
    signIn(['Platform.Admin']);
    const api = routes([
      {
        method: 'POST',
        path: '/api/cmp/v1/clocks/pause',
        respond: () => ({ body: { instanceId: 'c1', status: 'PAUSED', valueVersion: 2 } }),
      },
    ]);
    const { user } = render();
    await user.click(await screen.findByText('CLM / CLAIM / claim-1'));
    const drawer = await screen.findByRole('dialog');
    await user.click(await within(drawer).findByRole('button', { name: 'Παύση' }));
    const dialogs = await screen.findAllByRole('dialog');
    const dialog = dialogs.at(-1) ?? document.body;
    await user.click(within(dialog).getByRole('button', { name: 'Παύση' }));
    await vi.waitFor(() => {
      expect(api.callsTo('POST', '/api/cmp/v1/clocks/pause')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/cmp/v1/clocks/pause')[0]?.body).toEqual({ instanceId: 'c1' });
  });

  it('requires a note to extend and renders the server refusal in place', async () => {
    signIn(['Platform.Admin']);
    const api = routes([
      {
        method: 'POST',
        path: '/api/cmp/v1/clocks/extend',
        respond: () =>
          problem(409, 'CMP-ERR-EXTENSION-NOT-ALLOWED', 'Conflict', 'Clock cannot be extended.'),
      },
    ]);
    const { user } = render();
    await user.click(await screen.findByText('CLM / CLAIM / claim-3'));
    const drawer = await screen.findByRole('dialog');
    await user.click(await within(drawer).findByRole('button', { name: 'Παράταση' }));
    const dialogs = await screen.findAllByRole('dialog');
    const dialog = dialogs.at(-1) ?? document.body;
    // No note: nothing is sent.
    await user.click(within(dialog).getByRole('button', { name: 'Παράταση' }));
    expect(api.callsTo('POST', '/api/cmp/v1/clocks/extend')).toHaveLength(0);
    await user.type(
      within(dialog).getByRole('textbox', { name: /Σημείωση για τον εγκρίνοντα/ }),
      'DPO agreed',
    );
    await user.click(within(dialog).getByRole('button', { name: 'Παράταση' }));
    expect(await within(dialog).findByText('Clock cannot be extended.')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/cmp/v1/clocks/extend')[0]?.body).toEqual({
      instanceId: 'c3',
      extension: 'P7D',
      reason: 'DPO agreed',
    });
  });
});
