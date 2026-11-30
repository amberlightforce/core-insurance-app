import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import i18n from '../../../i18n';
import { mockApi, renderScreen } from '../../../test/mockApi';
import { RequestsPage } from './RequestsPage';

vi.setConfig({ testTimeout: 60_000 });

const screenOpts = { path: '/work/requests', url: '/work/requests' };

function signInAs(roles: string[]) {
  sessionStorage.setItem(
    'coreins.devSession',
    JSON.stringify({
      accessToken: 'test-token',
      expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id: 'dev', name: 'Dev User (synthetic)', roles },
    }),
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
});

afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

const request = (over: Record<string, unknown> = {}) => ({
  id: 'req-1',
  number: 'REQ-20261130-AB12CD34',
  requestType: 'ADDRESS_CHANGE',
  requesterRealm: 'STAFF',
  requesterRef: 'clerk',
  channel: 'UI',
  objectRef: 'POL/Policy/1234',
  subject: 'Change the mailing address',
  body: 'The customer moved.',
  status: 'OPEN',
  activityId: 'act-1',
  activityNumber: 'ACT-000001',
  queue: 'REQUESTS',
  slaPolicy: 'REQ-STD',
  targetAt: '2026-12-02T09:00:00Z',
  slaStatus: 'RUNNING',
  createdBy: 'clerk',
  createdAt: '2026-11-30T09:00:00Z',
  updatedAt: '2026-11-30T09:00:00Z',
  recordVersion: 1,
  ...over,
});

const thread = [
  { kind: 'SUBMITTED', body: 'The customer moved.', author: 'clerk', at: '2026-11-30T09:00:00Z' },
];

function routes(over: Record<string, unknown> = {}, extra: Parameters<typeof mockApi>[0] = []) {
  return [
    {
      method: 'GET' as const,
      path: '/api/wrk/v1/requests',
      respond: () => ({
        body: { items: [{ request: request(over) }], nextCursor: null, limit: 25 },
      }),
    },
    {
      method: 'GET' as const,
      path: '/api/wrk/v1/requests/req-1',
      respond: () => ({ body: { request: request({ ...over, messages: thread }) } }),
    },
    ...extra,
  ];
}

async function openFirst() {
  const user = userEvent.setup();
  const row = await screen.findByText('REQ-20261130-AB12CD34');
  await user.click(row);
  await screen.findByText('Change the mailing address', { selector: 'p' });
  return user;
}

describe('RequestsPage', () => {
  it('lists requests with status and service level and shows the thread', async () => {
    signInAs(['Staff.Underwriter']);
    mockApi(routes());
    renderScreen(<RequestsPage />, screenOpts);
    await openFirst();
    expect(screen.getByRole('list', { name: 'Messages of the request' })).toBeInTheDocument();
    expect(screen.getAllByText('Open').length).toBeGreaterThan(0);
    expect(screen.getAllByText('Within target').length).toBeGreaterThan(0);
  });

  it('replies to a request with the text and the request id', async () => {
    signInAs(['Staff.Underwriter']);
    const api = mockApi(
      routes({}, [
        {
          method: 'POST' as const,
          path: '/api/wrk/v1/requests/reply',
          respond: () => ({ body: { request: request({ status: 'ANSWERED' }) } }),
        },
      ]),
    );
    renderScreen(<RequestsPage />, screenOpts);
    const user = await openFirst();
    await user.click(screen.getByRole('button', { name: 'Reply' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('textbox'), 'Done, address updated.');
    await user.click(within(dialog).getByRole('button', { name: 'Send reply' }));
    await waitFor(() => {
      expect(api.calls.some((c) => c.method === 'POST')).toBe(true);
    });
    const post = api.calls.find((c) => c.method === 'POST');
    expect(post?.url.pathname).toBe('/api/wrk/v1/requests/reply');
    expect(post?.body).toEqual({ id: 'req-1', text: 'Done, address updated.' });
  });

  it('needs a reason to close an unanswered request', async () => {
    signInAs(['Staff.Underwriter']);
    const api = mockApi(routes());
    renderScreen(<RequestsPage />, screenOpts);
    const user = await openFirst();
    await user.click(screen.getByRole('button', { name: 'Close' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Close request' }));
    expect(await within(dialog).findByText('Enter a text.')).toBeInTheDocument();
    expect(api.calls.some((c) => c.method === 'POST')).toBe(false);
  });

  it('offers the complaint conversion to managers only', async () => {
    signInAs(['Staff.Underwriter']);
    mockApi(routes());
    const first = renderScreen(<RequestsPage />, screenOpts);
    await openFirst();
    expect(screen.queryByRole('button', { name: 'Convert to complaint' })).toBeNull();
    first.unmount();
    vi.unstubAllGlobals();
    signInAs(['Staff.UnderwritingManager']);
    mockApi(routes());
    renderScreen(<RequestsPage />, screenOpts);
    await openFirst();
    expect(screen.getByRole('button', { name: 'Convert to complaint' })).toBeInTheDocument();
  });

  it('shows the complaint number of a converted request and disables the commands', async () => {
    signInAs(['Staff.UnderwritingManager']);
    mockApi(routes({ status: 'CONVERTED', finalStatus: 'CLOSED', complaintNumber: 'CMP-0001' }));
    renderScreen(<RequestsPage />, screenOpts);
    await openFirst();
    expect(screen.getByText('This request became complaint CMP-0001.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reply' })).toBeDisabled();
  });

  it('refuses roles without request access', () => {
    signInAs(['Staff.Reinsurance']);
    mockApi([]);
    renderScreen(<RequestsPage />, screenOpts);
    expect(screen.getByText('Your role does not work back-office requests.')).toBeInTheDocument();
  });
});
