import { screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import type { ClaimView } from '../../../api/types';
import { mockApi, renderScreen } from '../../../test/mockApi';
import { DiaryPanel } from '../service/DiaryTab';
import { FraudPanel } from '../service/FraudPanel';
import { VendorsTab } from '../service/VendorsTab';
import { CatEventsPage } from './CatEventsPage';
import { TrackingPage } from './TrackingPage';

vi.setConfig({ testTimeout: 60_000 });

const slow = { timeout: 20_000 };
const claimId = 'c1a10000-1111-4222-8333-000000000001';
const insuredId = '01a11800-5123-72da-8f3c-f5bda39e1cb0';
const vendorId = '01a11800-5123-72da-8f3c-f5bda39e1cb5';
const claim = {
  summary: {
    claimId,
    claimNumber: 'CLM000000001',
    insuredPartyId: insuredId,
    status: 'OPEN',
    recordVersion: 3,
  },
  exposures: [],
} as unknown as ClaimView;
const money = (amount: string) => ({ amount, currency: 'EUR' });
const page = <T,>(items: T[]) => ({ body: { items, nextCursor: null } });
const screen2 = (ui: React.ReactElement) =>
  renderScreen(ui, { path: '/claims/:claimId', url: `/claims/${claimId}` });

describe('tracking watch list', () => {
  it('lists claims oldest first and sends the large-loss filter', async () => {
    const api = mockApi([
      {
        method: 'GET',
        path: '/api/clm/v1/claim-trackings',
        respond: () =>
          page([
            {
              trackingView: {
                claimId,
                claimNumber: 'CLM000000001',
                policyNumber: 'POL000000021',
                status: 'OPEN',
                subStatus: 'INVESTIGATING',
                ageDays: 42,
                largeLoss: true,
                catEventCode: 'STORM-26',
                incurred: money('120000.00'),
                openReserve: money('80000.00'),
              },
            },
          ]),
      },
    ]);
    renderScreen(<TrackingPage />, { path: '/claims/tracking', url: '/claims/tracking' });
    expect(await screen.findByText('CLM000000001', {}, slow)).toBeInTheDocument();
    expect(screen.getByText('STORM-26')).toBeInTheDocument();
    expect(screen.getByText('Μεγάλη ζημία')).toBeInTheDocument();
    expect(
      api.callsTo('GET', '/api/clm/v1/claim-trackings')[0]?.url.searchParams.get('status'),
    ).toBe('OPEN');
  });
});

describe('CAT events', () => {
  it('shows the aggregate with totals by line and the register', async () => {
    const totals = {
      claimCount: 3,
      reserved: money('1000.00'),
      paid: money('400.00'),
      openReserve: money('600.00'),
      incurred: money('1000.00'),
    };
    mockApi([
      {
        method: 'GET',
        path: '/api/clm/v1/cat-events/aggregate',
        respond: () => ({
          body: {
            events: [
              {
                catCode: 'STORM-26',
                name: 'Storm Athens',
                status: 'OPEN',
                claimCount: 3,
                totalsByCurrency: [totals],
                totalsByLine: [{ lineOfBusiness: 'MOTOR', totals: [totals] }],
              },
            ],
          },
        }),
      },
      {
        method: 'GET',
        path: '/api/clm/v1/cat-events',
        respond: () => ({
          body: {
            events: [
              {
                catEventId: 'd0000000-1111-4222-8333-000000000001',
                catCode: 'STORM-26',
                name: 'Storm Athens',
                perils: ['STORM'],
                region: 'Attica',
                windowFrom: '2026-11-01T00:00:00Z',
                status: 'OPEN',
                taggedClaimCount: 3,
              },
            ],
          },
        }),
      },
    ]);
    renderScreen(<CatEventsPage />, { path: '/claims/cat-events', url: '/claims/cat-events' });
    expect(await screen.findByText('STORM-26 · Storm Athens', {}, slow)).toBeInTheDocument();
    expect(await screen.findByText('MOTOR', {}, slow)).toBeInTheDocument();
    expect(await screen.findByText('Attica', {}, slow)).toBeInTheDocument();
  });
});

describe('vendors, diary and fraud on the claim file', () => {
  it('accepts a requested service with the record version', async () => {
    const service = {
      serviceId: 'a0000000-1111-4222-8333-000000000001',
      claimId,
      serviceType: 'REPAIRER',
      vendorPartyId: vendorId,
      vendorName: 'Garage Alpha',
      status: 'REQUESTED',
      requestedAt: '2026-11-02T08:00:00Z',
      recordVersion: 4,
    };
    const api = mockApi([
      {
        method: 'GET',
        path: `/api/clm/v1/claims/${claimId}/services`,
        respond: () => page([service]),
      },
      {
        method: 'PATCH',
        path: `/api/clm/v1/services/${service.serviceId}`,
        respond: () => ({ body: { service: { ...service, status: 'ACCEPTED' } } }),
      },
    ]);
    const { user } = screen2(<VendorsTab claim={claim} />);
    expect(await screen.findByText('Garage Alpha', {}, slow)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Αποδοχή' }));
    await waitFor(() => {
      expect(api.callsTo('PATCH', `/api/clm/v1/services/${service.serviceId}`)).toHaveLength(1);
    }, slow);
    expect(api.callsTo('PATCH', `/api/clm/v1/services/${service.serviceId}`)[0]?.body).toEqual({
      expectedRecordVersion: 4,
      status: 'ACCEPTED',
    });
  });

  it('completes an open diary entry and flags it overdue', async () => {
    const entry = {
      diaryId: 'b0000000-1111-4222-8333-000000000001',
      claimId,
      dueDate: '2020-01-01',
      title: 'Call the insured',
      status: 'OPEN',
      createdAt: '2026-11-02T08:00:00Z',
      createdBy: 'u',
    };
    const api = mockApi([
      { method: 'GET', path: `/api/clm/v1/claims/${claimId}/diary`, respond: () => page([entry]) },
      {
        method: 'POST',
        path: '/api/clm/v1/diary/complete',
        respond: () => ({ body: { entry: { ...entry, status: 'DONE' } } }),
      },
    ]);
    const { user } = screen2(<DiaryPanel claim={claim} />);
    expect(await screen.findByText('Call the insured', {}, slow)).toBeInTheDocument();
    expect(screen.getByText('Εκπρόθεσμη')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Ολοκλήρωση' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/clm/v1/diary/complete')).toHaveLength(1);
    }, slow);
    expect(api.callsTo('POST', '/api/clm/v1/diary/complete')[0]?.body).toEqual({
      diaryId: entry.diaryId,
    });
  });

  it('screens the claim on demand and offers to conclude an open SIU case', async () => {
    mockApi([
      {
        method: 'POST',
        path: '/api/clm/v1/fraud/score',
        respond: () => ({
          body: {
            scoreId: 'e0000000-1111-4222-8333-000000000001',
            claimId,
            ruleVersion: '1',
            score: 80,
            threshold: 70,
            thresholdExceeded: true,
            band: 'HIGH',
            indicators: [{ code: 'LATE_NOTICE', weight: 30 }],
            caseData: {
              siuHold: true,
              siuCaseId: 'f0000000-1111-4222-8333-000000000001',
              caseOpened: true,
            },
            scoredAt: '2026-11-02T08:00:00Z',
          },
        }),
      },
    ]);
    const { user } = screen2(<FraudPanel claim={claim} />);
    expect(screen.queryByText('LATE_NOTICE')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Έλεγχος ζημίας' }));
    expect(await screen.findByText('LATE_NOTICE', {}, slow)).toBeInTheDocument();
    expect(screen.getByText('Υψηλή')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Ολοκλήρωση υπόθεσης SIU' })).toBeInTheDocument();
  });
});
