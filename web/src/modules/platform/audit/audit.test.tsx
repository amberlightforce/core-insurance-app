import { screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import i18n from '../../../i18n';
import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import { AuditPage } from './AuditPage';
import { filterParams, emptyFilters, parseChanges } from './api';

vi.setConfig({ testTimeout: 60_000 });

const record = (over: Record<string, unknown> = {}) => ({
  auditId: '11111111-1111-4111-8111-111111111111',
  chainDate: '2026-11-28',
  sequence: 7,
  hash: 'b'.repeat(64),
  occurredAt: '2026-11-28T10:15:00Z',
  actorKind: 'USER',
  actorId: 'USER:dev:admin',
  operation: 'plt.Approval.decide',
  outcome: 'Succeeded',
  objectType: 'Approval',
  objectId: 'AP-1',
  correlationId: 'c0ffee00c0ffee00',
  changes: [
    { field: 'status', before: 'PendingApproval', after: 'Approved', pdClass: 'P0' },
    { field: 'holder.email', before: { redacted: true }, after: { redacted: true }, pdClass: 'P2' },
    { field: 'holder.name', before: 'Maria', after: 'Eleni', pdClass: 'P2' },
  ],
  ...over,
});

beforeEach(async () => {
  await i18n.changeLanguage('en');
});

describe('audit helpers', () => {
  it('builds the query from filters: blanks dropped, to is the next UTC midnight', () => {
    expect(
      filterParams({ ...emptyFilters, actor: ' bob ', from: '2026-11-01', to: '2026-11-30' }),
    ).toEqual({
      actor: 'bob',
      from: '2026-11-01T00:00:00.000Z',
      to: '2026-12-01T00:00:00.000Z',
    });
  });
  it('masks P2 changes even when sent in clear', () => {
    const [a, b] = parseChanges(record().changes).slice(1);
    expect(a?.masked).toBe(true);
    expect(b?.masked).toBe(true);
  });
});

describe('audit page', () => {
  const queryRoute = (body: unknown = { items: [record()], nextCursor: null }) => ({
    method: 'GET',
    path: '/api/plt/v1/audit/query',
    respond: () => ({ body }),
  });

  it('sends the typed filters and shows before/after with personal data masked', async () => {
    const api = mockApi([queryRoute()]);
    const { user } = renderScreen(<AuditPage />, { path: '/admin/audit', url: '/admin/audit' });
    await screen.findByText('plt.Approval.decide');
    await user.type(screen.getByRole('textbox', { name: 'Actor' }), 'USER:dev:admin');
    await user.click(screen.getByRole('button', { name: 'Search' }));
    await waitFor(() => {
      expect(api.callsTo('GET', '/api/plt/v1/audit/query').length).toBeGreaterThan(1);
    });
    const last = api.callsTo('GET', '/api/plt/v1/audit/query').at(-1);
    expect(decodeURIComponent(JSON.stringify(last))).toContain('actor=USER:dev:admin');

    await user.click(screen.getByText('plt.Approval.decide'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Approved')).toBeInTheDocument();
    expect(within(dialog).queryByText('Maria')).not.toBeInTheDocument();
    expect(within(dialog).queryByText('Eleni')).not.toBeInTheDocument();
    expect(within(dialog).getAllByText(/Hidden: personal data/).length).toBe(2);
  });

  it('shows a broken chain banner and the broken day', async () => {
    mockApi([
      queryRoute(),
      {
        method: 'POST',
        path: '/api/plt/v1/audit/verify',
        respond: () => ({
          body: {
            allValid: false,
            days: [
              { chainDate: '2026-11-27', records: 4, isValid: true },
              {
                chainDate: '2026-11-28',
                records: 9,
                isValid: false,
                brokenAtSequence: 3,
                problem: 'hash mismatch',
              },
            ],
          },
        }),
      },
    ]);
    const { user } = renderScreen(<AuditPage />, { path: '/admin/audit', url: '/admin/audit' });
    await user.click(await screen.findByRole('button', { name: 'Verify chain' }));
    expect((await screen.findAllByText('The chain is broken')).length).toBeGreaterThan(0);
    expect(screen.getByText(/broken at record 3/)).toBeInTheDocument();
  });

  it('shows the no-permission state on 403', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/plt/v1/audit/query',
        respond: () => problem(403, 'PLT-ERR-FORBIDDEN', 'Forbidden'),
      },
    ]);
    renderScreen(<AuditPage />, { path: '/admin/audit', url: '/admin/audit' });
    expect(await screen.findByText(/permission/i)).toBeInTheDocument();
  });
});
