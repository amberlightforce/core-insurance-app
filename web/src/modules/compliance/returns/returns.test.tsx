/* eslint-disable @typescript-eslint/no-non-null-assertion -- test lookups */
import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { DevSession } from '../../../dev-auth/devAuth';
import { expectNoA11yViolations } from '../../../test/axe';
import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import type { AnnualReturnView, EnfiaConfirmationView } from './api';
import { parseImportLines } from './parseImport';
import { EnfiaPage } from './EnfiaPage';
import { ReturnPage } from './ReturnPage';
import { ReturnsListPage } from './ReturnsListPage';

vi.setConfig({ testTimeout: 60_000 });

const id = '22222222-2222-4222-8222-222222222222';

function signIn(actor: string) {
  const session: DevSession = {
    accessToken: 'test',
    expiresAt: '2099-01-01T00:00:00Z',
    user: {
      id: actor,
      name: actor,
      roles: ['Staff.ComplianceOfficer'],
      actorKey: `USER:dev:${actor}`,
    },
  };
  sessionStorage.setItem('coreins.devSession', JSON.stringify(session));
}

const annualReturn = (over: Partial<AnnualReturnView> = {}): AnnualReturnView => ({
  returnId: id,
  number: 'AR-2025-0001',
  returnType: 'A1004',
  referencePeriod: '2025',
  version: 1,
  status: 'READY',
  recordCount: 2,
  findings: [
    { code: 'AFM_CHECK_DIGIT', severity: 'WARNING', lineNo: 2, field: 'afm', message: 'Bad digit' },
  ],
  blockingCount: 0,
  warningCount: 1,
  rulesLegalStatus: 'Unverified',
  overdue: false,
  approvalStatus: 'PENDING',
  preparedBy: 'dev:prep',
  requestedBy: 'dev:prep',
  history: [],
  ...over,
});

beforeEach(() => {
  signIn('checker');
});
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

describe('Annual returns', () => {
  it('lists returns', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/cmp/v1/annual-returns/query',
        respond: () => ({ body: { items: [annualReturn()], nextCursor: null } }),
      },
    ]);
    renderScreen(<ReturnsListPage />, { path: '/compliance/returns', url: '/compliance/returns' });
    expect(await screen.findByText('AR-2025-0001')).toBeInTheDocument();
    await expectNoA11yViolations();
  });

  it('shows the source-unavailable problem when generating', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/cmp/v1/annual-returns/query',
        respond: () => ({ body: { items: [], nextCursor: null } }),
      },
      {
        method: 'POST',
        path: '/api/cmp/v1/annual-returns/generate',
        respond: () =>
          problem(409, 'CMP-ERR-RETURN-SOURCE-UNAVAILABLE', 'Source unavailable', 'No source.'),
      },
    ]);
    const { user } = renderScreen(<ReturnsListPage />, {
      path: '/compliance/returns',
      url: '/compliance/returns',
    });
    await user.type((await screen.findAllByLabelText(/Έτος αναφοράς/))[1]!, '2025');
    await user.click(screen.getByRole('button', { name: 'Δημιουργία κατάστασης' }));
    expect(await screen.findByText('CMP-ERR-RETURN-SOURCE-UNAVAILABLE')).toBeInTheDocument();
  });

  it('lets another user approve a ready return', async () => {
    const api = mockApi([
      {
        method: 'GET',
        path: `/api/cmp/v1/annual-returns/${id}`,
        respond: () => ({ body: { annualReturn: annualReturn() } }),
      },
      {
        method: 'POST',
        path: '/api/cmp/v1/annual-returns/approve',
        respond: () => ({
          body: { annualReturn: annualReturn({ approvalStatus: 'APPROVED' }) },
        }),
      },
    ]);
    const { user } = renderScreen(<ReturnPage />, {
      path: '/compliance/returns/:id',
      url: `/compliance/returns/${id}`,
    });
    expect(await screen.findByText('AFM_CHECK_DIGIT')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Έγκριση' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Έγκριση' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/cmp/v1/annual-returns/approve')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/cmp/v1/annual-returns/approve')[0]?.body).toEqual({
      id,
      decision: 'APPROVE',
    });
  });

  it('does not offer approve to the preparer', async () => {
    signIn('prep');
    mockApi([
      {
        method: 'GET',
        path: `/api/cmp/v1/annual-returns/${id}`,
        respond: () => ({ body: { annualReturn: annualReturn() } }),
      },
    ]);
    renderScreen(<ReturnPage />, {
      path: '/compliance/returns/:id',
      url: `/compliance/returns/${id}`,
    });
    expect(await screen.findByText(/Ετοιμάσατε ή ζητήσατε εσείς/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Έγκριση' })).not.toBeInTheDocument();
  });

  it('lists ENFIA confirmations', async () => {
    const row: EnfiaConfirmationView = {
      confirmationId: '33333333-3333-4333-8333-333333333333',
      batchId: '44444444-4444-4444-8444-444444444444',
      referenceYear: 2025,
      taxpayerAfmMasked: '*****123',
      propertyId: 'ATAK-1',
      status: 'PROPOSED',
      proposal: 'CONFIRM',
      matchedPolicyNumber: 'POL-1',
      coverDays: 365,
      requiredCoverDays: 365,
      decision: 'CONFIRM',
      rulesLegalStatus: 'Unverified',
      dueDate: '2026-12-31',
    };
    mockApi([
      {
        method: 'GET',
        path: '/api/cmp/v1/enfia-confirmations/query',
        respond: () => ({ body: { items: [row], nextCursor: null } }),
      },
    ]);
    const { container } = renderScreen(<EnfiaPage />, {
      path: '/compliance/returns/enfia',
      url: '/compliance/returns/enfia',
    });
    expect(await screen.findByText('ATAK-1')).toBeInTheDocument();
    // Scoped: a toast left over from the approve test above is outside this screen.
    await expectNoA11yViolations(container);
  });

  it('parses import lines', () => {
    expect(parseImportLines('123;ATAK-1\n456,ATAK-2,POL-9\n')).toEqual([
      { taxpayerAfm: '123', propertyId: 'ATAK-1' },
      { taxpayerAfm: '456', propertyId: 'ATAK-2', declaredPolicyNumber: 'POL-9' },
    ]);
    expect(parseImportLines('only-one')).toBeNull();
  });
});
