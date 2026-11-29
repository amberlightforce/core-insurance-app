import { screen, waitFor, within } from '@testing-library/react';
import type { ReactElement } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import i18n from '../../../i18n';

import { mockApi, problem, renderScreen, type MockRoute } from '../../../test/mockApi';
import { AccountsTab } from './AccountsTab';
import { ConsentTab } from './ConsentTab';
import { PoliciesTab } from './PoliciesTab';
import { RelationshipsTab } from './RelationshipsTab';
import { RolesTab } from './RolesTab';
import { parseRuleCodes } from './ruleCodes';
import { VulnerabilityTab } from './VulnerabilityTab';

beforeEach(async () => {
  await i18n.changeLanguage('en');
});

afterEach(() => {
  vi.unstubAllGlobals();
});

const pid = '01a11800-5123-72da-8f3c-f5bda39e1cb0';
const page = (items: unknown[]) => ({ items, nextCursor: null, limit: 100 });
const render = (el: ReactElement) => renderScreen(el, { path: '/x', url: '/x' });

interface Case {
  name: string;
  element: ReactElement;
  method: string;
  path: string;
  empty: unknown;
  emptyText: RegExp;
}

const cases: Case[] = [
  {
    name: 'roles',
    element: <RolesTab partyId={pid} />,
    method: 'GET',
    path: '/api/pty/v1/party-roles/query',
    empty: page([]),
    emptyText: /No roles/,
  },
  {
    name: 'relationships',
    element: <RelationshipsTab partyId={pid} />,
    method: 'GET',
    path: '/api/pty/v1/relationships/query',
    empty: page([]),
    emptyText: /No relationships/,
  },
  {
    name: 'accounts',
    element: <AccountsTab partyId={pid} />,
    method: 'GET',
    path: '/api/pty/v1/accounts/search',
    empty: page([]),
    emptyText: /No accounts/,
  },
  {
    name: 'policies',
    element: <PoliciesTab partyId={pid} />,
    method: 'POST',
    path: '/api/pol/v1/policies/search',
    empty: page([]),
    emptyText: /No policies/,
  },
  {
    name: 'consent',
    element: <ConsentTab partyId={pid} />,
    method: 'GET',
    path: '/api/pty/v1/consents/query',
    empty: page([]),
    emptyText: /No consents recorded/,
  },
];

describe.each(cases)('$name tab', (c) => {
  const route = (respond: MockRoute['respond']): MockRoute[] => [
    { method: c.method, path: c.path, respond },
    {
      method: 'POST',
      path: '/api/pty/v1/communication-preferences/resolve',
      respond: () => problem(422, 'PTY-ERR-NOPE', 'No'),
    },
  ];

  it('shows the empty state', async () => {
    mockApi(route(() => ({ body: c.empty })));
    render(c.element);
    expect(await screen.findByText(c.emptyText)).toBeInTheDocument();
  });

  it('shows the error with a retry', async () => {
    mockApi(route(() => problem(500, 'PLT-ERR-INTERNAL', 'Boom')));
    render(c.element);
    expect(await screen.findByText('Boom')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });

  it('shows a permission message on 403', async () => {
    mockApi(route(() => ({ status: 403, body: undefined })));
    render(c.element);
    expect(await screen.findByText(/permission/i)).toBeInTheDocument();
  });
});

describe('vulnerability tab', () => {
  const query = (items: unknown[]): MockRoute => ({
    method: 'GET',
    path: '/api/pty/v1/vulnerabilities/query',
    respond: () => ({ body: page(items) }),
  });

  it('shows the empty state, and errors', async () => {
    mockApi([query([{ partyId: pid, flag: false, ruleCodes: [] }])]);
    render(<VulnerabilityTab partyId={pid} />);
    expect(await screen.findByText('Not flagged')).toBeInTheDocument();
  });

  it('shows an error and a 403', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/pty/v1/vulnerabilities/query',
        respond: () => problem(500, 'PLT-ERR-INTERNAL', 'Boom'),
      },
    ]);
    render(<VulnerabilityTab partyId={pid} />);
    expect(await screen.findByText('Boom')).toBeInTheDocument();
  });

  it('shows a permission message on 403', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/pty/v1/vulnerabilities/query',
        respond: () => ({ status: 403, body: undefined }),
      },
    ]);
    render(<VulnerabilityTab partyId={pid} />);
    expect(await screen.findByText(/permission/i)).toBeInTheDocument();
  });

  it('flags the party with the entered rule codes', async () => {
    const api = mockApi([
      query([{ partyId: pid, flag: false, ruleCodes: [] }]),
      {
        method: 'POST',
        path: '/api/pty/v1/vulnerabilities/record',
        respond: () => ({ body: { partyId: pid, flag: true, ruleCodes: ['PAPER_ONLY'] } }),
      },
    ]);
    const { user } = render(<VulnerabilityTab partyId={pid} />);
    await user.click(await screen.findByRole('button', { name: 'Flag as vulnerable' }));
    await user.type(screen.getByLabelText('Handling rules'), 'paper_only');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/pty/v1/vulnerabilities/record')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/pty/v1/vulnerabilities/record')[0]?.body).toEqual({
      partyId: pid,
      ruleCodes: ['PAPER_ONLY'],
    });
  });

  it('removes the flag', async () => {
    const api = mockApi([
      query([{ partyId: pid, flag: true, ruleCodes: ['PAPER_ONLY'] }]),
      {
        method: 'POST',
        path: '/api/pty/v1/vulnerabilities/remove',
        respond: () => ({ body: { partyId: pid, flag: false, ruleCodes: [] } }),
      },
    ]);
    const { user } = render(<VulnerabilityTab partyId={pid} />);
    await user.click(await screen.findByRole('button', { name: 'Remove flag' }));
    await user.click(
      within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Remove flag' }),
    );
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/pty/v1/vulnerabilities/remove')).toHaveLength(1);
    });
  });

  it('parses rule codes', () => {
    expect(parseRuleCodes('a_b, C ,a_b')).toEqual(['A_B', 'C']);
    expect(parseRuleCodes('bad code!')).toBeNull();
  });
});

describe('consent tab withdraw', () => {
  it('withdraws a granted consent with purpose and channel', async () => {
    const granted = {
      consentId: 'c1',
      partyId: pid,
      purpose: 'MARKETING',
      channel: 'EMAIL',
      kind: 'GIVEN',
      state: 'GRANTED',
      source: 'PORTAL',
      proofRef: 'p',
      recordedAt: '2026-11-01T10:00:00Z',
      recordedBy: 'u',
    };
    const api = mockApi([
      {
        method: 'GET',
        path: '/api/pty/v1/consents/query',
        respond: () => ({ body: page([granted]) }),
      },
      {
        method: 'POST',
        path: '/api/pty/v1/communication-preferences/resolve',
        respond: () => ({
          body: { channel: 'POST', language: 'el', medium: 'PAPER', proof: 'FALLBACK:POST' },
        }),
      },
      {
        method: 'POST',
        path: '/api/pty/v1/consents/withdraw',
        respond: () => ({ body: { consent: { ...granted, state: 'WITHDRAWN' } } }),
      },
    ]);
    const { user } = render(<ConsentTab partyId={pid} />);
    await user.click(await screen.findByRole('button', { name: /Withdraw consent for Marketing/ }));
    const submit = await screen.findAllByRole('button', { name: 'Withdraw consent' });
    expect(submit.length).toBeGreaterThan(0);
    await user.click(
      within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Withdraw consent' }),
    );
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/pty/v1/consents/withdraw')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/pty/v1/consents/withdraw')[0]?.body).toEqual({
      partyId: pid,
      purpose: 'MARKETING',
      channel: 'EMAIL',
    });
  });
});
