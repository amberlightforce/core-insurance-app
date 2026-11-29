import { screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { DevSession } from '../../../dev-auth/devAuth';
import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import { redressAwarded } from './abilities';
import { ComplaintCasePage } from './ComplaintCasePage';
import { sameActor, type ComplaintCase } from './api';

vi.setConfig({ testTimeout: 60_000 });

const id = '33333333-3333-4333-8333-333333333333';
const day = 86_400_000;
const iso = (offset: number) => new Date(Date.now() + offset).toISOString();

function signIn(actorKey = 'USER:dev:dpo') {
  const session: DevSession = {
    accessToken: 'test',
    expiresAt: '2099-01-01T00:00:00Z',
    user: { id: 'dpo', name: 'dpo', roles: ['compliance_officer'], actorKey },
  };
  sessionStorage.setItem('coreins.devSession', JSON.stringify(session));
}

function caseOf(
  complaint: NonNullable<ComplaintCase['complaint']>,
  deadlines: ComplaintCase['deadlines'] = [
    {
      clockCode: 'CMP_COMPLAINT_REPLY',
      status: 'RUNNING',
      deadline: iso(20 * day),
      instanceId: 'c1',
    },
  ],
): ComplaintCase {
  return {
    number: 'CMP-2026-0001',
    deadlines,
    complaint: {
      complaintId: id,
      number: 'CMP-2026-0001',
      channel: 'EMAIL',
      category: 'CLAIMS_HANDLING',
      description: 'The claim took too long.',
      receivedAt: iso(-10 * day),
      createdBy: 'dev:dpo',
      links: [{ module: 'POL', type: 'POLICY', id: 'pol-1' }],
      ...complaint,
    },
  };
}

const get = (body: ComplaintCase) => ({
  method: 'GET' as const,
  path: `/api/cmp/v1/complaints/${id}`,
  respond: () => ({ body }),
});

const render = () =>
  renderScreen(<ComplaintCasePage />, {
    path: '/compliance/complaints/:id',
    url: `/compliance/complaints/${id}`,
  });

beforeEach(() => {
  signIn();
});
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

describe('Complaint case page', () => {
  it('shows the header, the reply clock and the linked policy', async () => {
    mockApi([get(caseOf({ status: 'RECEIVED' }))]);
    render();
    expect(await screen.findByText('CMP-2026-0001')).toBeInTheDocument();
    expect(screen.getByText('The claim took too long.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'pol-1' })).toHaveAttribute('href', '/policies/pol-1');
    // The acknowledgement clock is not configured: the page says so instead of hiding it.
    expect(screen.getByText(/Δεν έχει οριστεί: η προθεσμία επιβεβαίωσης/)).toBeInTheDocument();
  });

  it('flags a missing rule', async () => {
    mockApi([get(caseOf({ status: 'RECEIVED', rulesMissing: true }, []))]);
    render();
    expect(await screen.findByText('Δεν ορίστηκε προθεσμία απάντησης')).toBeInTheDocument();
  });

  it('acknowledges a received complaint and reuses the idempotency key on retry', async () => {
    let attempts = 0;
    const api = mockApi([
      get(caseOf({ status: 'RECEIVED' })),
      {
        method: 'POST',
        path: '/api/cmp/v1/complaints/acknowledge',
        respond: () => {
          attempts += 1;
          return attempts === 1
            ? problem(409, 'CMP-ERR-COMPLAINT-STATE', 'State conflict', 'Wrong state')
            : { body: caseOf({ status: 'ACKNOWLEDGED' }) };
        },
      },
    ]);
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: 'Επιβεβαίωση παραλαβής' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Επιβεβαίωση' }));
    expect(await within(dialog).findByText('Wrong state')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Επιβεβαίωση' }));
    await vi.waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    });
    const posts = api.callsTo('POST', '/api/cmp/v1/complaints/acknowledge');
    expect(posts).toHaveLength(2);
    expect(posts[0]?.headers.get('Idempotency-Key')).toBe(posts[1]?.headers.get('Idempotency-Key'));
    expect(posts[0]?.body).toEqual({ id });
  });

  it('submits a reply with outcome and redress', async () => {
    const api = mockApi([
      get(caseOf({ status: 'UNDER_INVESTIGATION' })),
      {
        method: 'POST',
        path: '/api/cmp/v1/complaints/submit-reply',
        respond: () => ({ body: caseOf({ status: 'ANSWERED' }) }),
      },
    ]);
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: 'Υποβολή απάντησης' }));
    const dialog = await screen.findByRole('dialog');
    // Empty form: nothing is sent, the fields are marked.
    await user.click(within(dialog).getByRole('button', { name: 'Υποβολή απάντησης' }));
    expect(api.callsTo('POST', '/api/cmp/v1/complaints/submit-reply')).toHaveLength(0);
    await user.click(within(dialog).getByRole('button', { name: /Έκβαση/ }));
    await user.click(await screen.findByRole('option', { name: 'Έγινε δεκτό' }));
    await user.type(within(dialog).getByRole('textbox', { name: /Απάντηση προς/ }), 'Sorry.');
    await user.type(within(dialog).getByRole('textbox', { name: /Αποζημίωση/ }), '120.50');
    await user.click(within(dialog).getByRole('button', { name: 'Υποβολή απάντησης' }));
    await vi.waitFor(() => {
      expect(api.callsTo('POST', '/api/cmp/v1/complaints/submit-reply')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/cmp/v1/complaints/submit-reply')[0]?.body).toEqual({
      id,
      outcome: 'UPHELD',
      replyText: 'Sorry.',
      redressAmount: '120.50',
    });
  });

  it('offers approval to a second user only', async () => {
    const pending = caseOf({
      status: 'UNDER_INVESTIGATION',
      replyStatus: 'PENDING_APPROVAL',
      replyAuthor: 'dev:other',
      replyText: 'Rejected, sorry.',
      outcome: 'rejected',
    });
    mockApi([get(pending)]);
    render();
    expect(await screen.findByRole('button', { name: 'Έλεγχος απάντησης' })).toBeInTheDocument();
    expect(screen.queryByText('Συντάξατε εσείς την απάντηση')).not.toBeInTheDocument();
  });

  it('hides approval from the maker and explains why', async () => {
    mockApi([
      get(
        caseOf({
          status: 'UNDER_INVESTIGATION',
          replyStatus: 'PENDING_APPROVAL',
          replyAuthor: 'dev:dpo',
          replyText: 'Rejected, sorry.',
        }),
      ),
    ]);
    render();
    expect(await screen.findByText('Συντάξατε εσείς την απάντηση')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Έλεγχος απάντησης' })).not.toBeInTheDocument();
  });

  it('shows the redress-unpaid problem when closing an awarded complaint', async () => {
    mockApi([
      get(caseOf({ status: 'ANSWERED', outcome: 'upheld', redressAmount: '900', rootCause: 'x' })),
      {
        method: 'POST',
        path: '/api/cmp/v1/complaints/close',
        respond: () => problem(409, 'CMP-ERR-REDRESS-UNPAID', 'Redress unpaid', 'Pay it first'),
      },
    ]);
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: 'Κλείσιμο' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: /Αναφορά πληρωμής/ }), 'PAY-1');
    await user.click(within(dialog).getByRole('button', { name: 'Κλείσιμο παραπόνου' }));
    expect(await within(dialog).findByText('Pay it first')).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('renders a 403 from a command', async () => {
    mockApi([
      get(caseOf({ status: 'ANSWERED' })),
      {
        method: 'POST',
        path: '/api/cmp/v1/complaints/escalate',
        respond: () => problem(403, 'FORBIDDEN', 'Forbidden'),
      },
    ]);
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: 'Κλιμάκωση' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Κλιμάκωση' }));
    expect(await within(dialog).findByRole('alert')).toBeInTheDocument();
  });

  it('shows not found', async () => {
    mockApi([
      {
        method: 'GET',
        path: `/api/cmp/v1/complaints/${id}`,
        respond: () => problem(404, 'NOT-FOUND', 'Not found'),
      },
    ]);
    render();
    expect(await screen.findByText('Αυτό το παράπονο δεν υπάρχει.')).toBeInTheDocument();
  });
});

describe('complaint case helpers', () => {
  it('reads redress and actors', () => {
    expect(redressAwarded('0.00')).toBe(false);
    expect(redressAwarded(undefined)).toBe(false);
    expect(redressAwarded('120.5')).toBe(true);
    expect(redressAwarded('abc')).toBe(true);
    expect(sameActor('USER:dev:dpo', 'dev:dpo')).toBe(true);
    expect(sameActor('USER:dev:dpo', 'dev:other')).toBe(false);
    expect(sameActor('', '')).toBe(false);
  });
});
