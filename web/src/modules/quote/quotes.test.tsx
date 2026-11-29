import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { expectNoA11yViolations } from '../../test/axe';
import * as fx from '../../test/fixtures';
import { mockApi, problem, renderScreen } from '../../test/mockApi';
import { compareVersions } from './compareVersions';
import { QuoteJobPage } from './QuoteJobPage';
import { QuotesListPage } from './QuotesListPage';

vi.setConfig({ testTimeout: 30_000 });

afterEach(() => {
  vi.unstubAllGlobals();
});

const money = (amount: string) => ({ amount, currency: 'EUR' });
const version = (no: number, total: string, plate: string, state = 'QUOTED') => ({
  quoteId: `bbbbbbbb-1111-4222-8333-00000000000${String(no)}`,
  versionNo: no,
  state,
  draftVersion: 1,
  riskTree: {
    vehicles: [{ locator: 'v1', plate, use: 'PRIVATE' }],
    drivers: [],
    coverages: [],
    questionSets: [],
  },
  premium: money(total),
  taxes: money('0.00'),
  total: money(total),
  charges: [],
  issues: [],
});

const listItem = {
  jobId: fx.jobId,
  jobNumber: 'JOB000000042',
  jobType: 'SUBMISSION',
  state: 'QUOTED',
  policyholderPartyId: fx.partyId,
  productCode: 'MOTOR',
  producerCode: 'P-100',
  currentVersionNo: 2,
  recordVersion: 5,
  total: money('432.35'),
  createdAt: '2026-11-01T09:00:00Z',
};

const partyRoute = {
  method: 'GET',
  path: `/api/pty/v1/parties/${fx.partyId}`,
  respond: () => ({ status: 404, body: {} }),
};

const jobView = {
  jobId: fx.jobId,
  jobNumber: 'JOB000000042',
  jobType: 'SUBMISSION',
  state: 'QUOTED',
  referred: false,
  policyId: fx.jobId,
  policyholderPartyId: fx.partyId,
  productCode: 'MOTOR',
  productVersion: 1,
  channel: 'STAFF',
  quoteType: 'FULL',
  effectiveAt: '2026-12-01T00:00:00Z',
  expirationAt: '2027-12-01T00:00:00Z',
  currency: 'EUR',
  currentVersionNo: 2,
  recordVersion: 5,
  versions: [version(1, '400.00', 'ABC1234', 'SUPERSEDED'), version(2, '432.35', 'XYZ9876')],
  createdAt: '2026-11-01T09:00:00Z',
};

const renderList = () =>
  renderScreen(<QuotesListPage />, { path: '/policies/quotes', url: '/policies/quotes' });

describe('compareVersions', () => {
  it('reports changed premium and risk fields and leaves equal ones unchanged', () => {
    const rows = compareVersions(
      version(1, '400.00', 'ABC1234') as never,
      version(2, '432.35', 'XYZ9876') as never,
    );
    const changed = rows.filter((r) => r.changed).map((r) => r.path);
    expect(changed).toContain('total');
    expect(changed).toContain('vehicles[v1].plate');
    expect(rows.find((r) => r.path === 'vehicles[v1].use')?.changed).toBe(false);
  });
});

describe('QuotesListPage', () => {
  it('lists quotes with filters and sends requote with the record version', async () => {
    const api = mockApi([
      partyRoute,
      {
        method: 'GET',
        path: '/api/pol/v1/jobs',
        respond: () => ({ body: { items: [listItem], nextCursor: null } }),
      },
      {
        method: 'POST',
        path: '/api/pol/v1/jobs/requote',
        respond: () => ({ body: { jobId: fx.jobId, versionNo: 3, recordVersion: 6 } }),
      },
    ]);
    const { container, user } = renderList();
    const grid = await screen.findByRole('grid', { name: 'Προσφορές' });
    expect(await within(grid).findByText('JOB000000042')).toBeInTheDocument();
    expect(api.callsTo('GET', '/api/pol/v1/jobs')[0]?.url.searchParams.get('jobType')).toBe(
      'SUBMISSION',
    );
    await expectNoA11yViolations(container);

    await user.click(within(grid).getByRole('button', { name: 'Επανατιμολόγηση' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Επανατιμολόγηση' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/pol/v1/jobs/requote')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/pol/v1/jobs/requote')[0]?.body).toMatchObject({
      jobId: fx.jobId,
      versionNo: 2,
      expectedRecordVersion: 5,
      ratingArtefact: 'IN_FORCE_NOW',
    });
  });

  it('requires a reason before marking a quote not taken', async () => {
    const api = mockApi([
      partyRoute,
      {
        method: 'GET',
        path: '/api/pol/v1/jobs',
        respond: () => ({ body: { items: [listItem], nextCursor: null } }),
      },
    ]);
    const { user } = renderList();
    const grid = await screen.findByRole('grid', { name: 'Προσφορές' });
    await user.click(await within(grid).findByRole('button', { name: 'Δεν ελήφθη' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Δεν ελήφθη' }));
    expect(await within(dialog).findByText('Επιλέξτε αιτία.')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/pol/v1/jobs/not-taken')).toHaveLength(0);
  });

  it('shows the empty state and the forbidden state', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/pol/v1/jobs',
        respond: () => ({ body: { items: [], nextCursor: null } }),
      },
    ]);
    const first = renderList();
    expect(
      await screen.findByText('Καμία προσφορά δεν ταιριάζει με τα φίλτρα.'),
    ).toBeInTheDocument();
    first.unmount();
    mockApi([
      {
        method: 'GET',
        path: '/api/pol/v1/jobs',
        respond: () => problem(403, 'AUTH-FORBIDDEN', 'Forbidden'),
      },
    ]);
    renderList();
    expect(await screen.findByRole('alert')).toBeInTheDocument();
  });
});

describe('QuoteJobPage', () => {
  it('compares two versions side by side', async () => {
    mockApi([
      {
        method: 'GET',
        path: `/api/pol/v1/jobs/${fx.jobId}`,
        respond: () => ({ body: { job: jobView } }),
      },
    ]);
    const { container } = renderScreen(<QuoteJobPage />, {
      path: '/policies/quotes/:jobId',
      url: `/policies/quotes/${fx.jobId}`,
    });
    expect(
      await screen.findByRole('heading', { level: 1, name: /JOB000000042/ }),
    ).toBeInTheDocument();
    const table = await screen.findByRole('grid', { name: 'Σύγκριση εκδόσεων' });
    expect(within(table).getByText('vehicles[v1].plate')).toBeInTheDocument();
    expect(within(table).getByText('XYZ9876')).toBeInTheDocument();
    expect(within(table).queryByText('vehicles[v1].use')).not.toBeInTheDocument();
    await expectNoA11yViolations(container);
  });
});
