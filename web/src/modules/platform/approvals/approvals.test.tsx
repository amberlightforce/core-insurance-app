import { screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import i18n from '../../../i18n';
import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import { ApprovalDetailPage } from './ApprovalDetailPage';
import { ApprovalsPage } from './ApprovalsPage';

const session = vi.hoisted(() => ({ id: 'checker' }));
vi.mock('../../../dev-auth/devAuth', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../../dev-auth/devAuth')>()),
  useDevSession: () => ({
    user: {
      id: session.id,
      actorKey: `USER:dev:${session.id}`,
      name: 'Synthetic',
      roles: ['Staff.ClaimsManager'],
    },
  }),
}));
vi.setConfig({ testTimeout: 60_000 });

const findDialog = () =>
  waitFor(() => {
    const el = document.querySelector<HTMLElement>('[role="dialog"], [role="alertdialog"]');
    if (!el) throw new Error('no dialog');
    return el;
  });

const requestId = '11111111-1111-4111-8111-111111111111';
const hash = 'a'.repeat(64);
const view = (status = 'PendingApproval', maker = 'USER:dev:maker') => ({
  requestId,
  type: 'FIN.LEVY_RETURN',
  objectRef: { module: 'FIN', type: 'LevyReturn', id: 'LR-2026-Q3' },
  payloadHash: hash,
  status,
  maker: { kind: 'USER', id: maker },
  authority: { type: 'FIN.LEVY', amount: { amount: '12500.00', currency: 'EUR' } },
  referralRole: 'Staff.ClaimsManager',
  diff: { 'levy.total': '12500.00 EUR' },
  requestedAt: new Date(Date.now() - 26 * 3600_000).toISOString(),
  version: 1,
});

beforeEach(async () => {
  session.id = 'checker';
  await i18n.changeLanguage('en');
});

describe('approvals inbox', () => {
  it('lists pending requests with type, maker, amount and age, and opens one', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/plt/v1/approval',
        respond: () => ({
          body: { items: [{ request: view(), decision: null }], nextCursor: null },
        }),
      },
    ]);
    const { user } = renderScreen(<ApprovalsPage />, {
      path: '/admin/approvals',
      url: '/admin/approvals',
    });
    await screen.findByText('Levy return');
    expect(screen.getByText('USER:dev:maker')).toBeInTheDocument();
    expect(screen.getByText('1 d 2 h')).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: /Requested by me/ }));
    expect(await screen.findByText('Your own requests are not listed')).toBeInTheDocument();
  });
});

describe('approval detail', () => {
  const routes = (decide?: () => { status?: number; body?: unknown }) => [
    {
      method: 'GET',
      path: `/api/plt/v1/approval/${requestId}`,
      respond: () => ({
        body: {
          request: view(
            'PendingApproval',
            session.id === 'maker' ? 'USER:dev:maker' : 'USER:dev:maker',
          ),
          decision: null,
        },
      }),
    },
    {
      method: 'POST',
      path: '/api/plt/v1/approval/decide',
      respond: () => decide?.() ?? { body: { request: view('Approved'), decision: {} } },
    },
    {
      method: 'POST',
      path: '/api/plt/v1/approval/withdraw',
      respond: () => ({
        body: {
          approvalRequestId: requestId,
          status: 'Withdrawn',
          withdrawnAt: new Date().toISOString(),
        },
      }),
    },
  ];
  const open = () =>
    renderScreen(<ApprovalDetailPage />, {
      path: '/admin/approvals/:id',
      url: `/admin/approvals/${requestId}`,
    });

  it('approves with a required comment, sending the reviewed hash', async () => {
    const api = mockApi(routes());
    const { user } = open();
    await user.click(await screen.findByRole('button', { name: 'Approve' }));
    const dialog = await findDialog();
    await user.click(within(dialog).getByRole('button', { name: 'Approve' }));
    expect(await within(dialog).findByText('Enter a comment.')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/plt/v1/approval/decide')).toHaveLength(0);
    await user.type(within(dialog).getByRole('textbox'), 'Checked against the return');
    await user.click(within(dialog).getByRole('button', { name: 'Approve' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/plt/v1/approval/decide')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/plt/v1/approval/decide')[0]?.body).toEqual({
      requestId,
      decision: 'Approve',
      payloadHash: hash,
      comment: 'Checked against the return',
    });
  });

  it('shows the server refusal in the dialog and keeps it open', async () => {
    mockApi(
      routes(() =>
        problem(403, 'PLT-ERR-SELF-APPROVAL', 'Self approval', 'The maker cannot decide.'),
      ),
    );
    const { user } = open();
    await user.click(await screen.findByRole('button', { name: 'Reject' }));
    const dialog = await findDialog();
    await user.type(within(dialog).getByRole('textbox'), 'No');
    await user.click(within(dialog).getByRole('button', { name: 'Reject' }));
    expect(
      await within(dialog).findByText(/You cannot approve a request you submitted yourself/),
    ).toBeInTheDocument();
  });

  it('offers withdraw but never approve to the maker', async () => {
    session.id = 'maker';
    const api = mockApi(routes());
    const { user } = open();
    expect(await screen.findByText('You made this request')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Withdraw request' }));
    const dialog = await findDialog();
    await user.type(within(dialog).getByRole('textbox'), 'Wrong period');
    await user.click(within(dialog).getByRole('button', { name: 'Withdraw' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/plt/v1/approval/withdraw')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/plt/v1/approval/withdraw')[0]?.body).toEqual({
      approvalRequestId: requestId,
      reason: 'Wrong period',
    });
  });
});
