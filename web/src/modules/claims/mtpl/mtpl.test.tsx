import { screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import type { ClaimView } from '../../../api/types';
import { expectNoA11yViolations } from '../../../test/axe';
import { mockApi, problem, renderScreen, type MockRoute } from '../../../test/mockApi';
import type { ExposureClockView, StatutoryOfferView } from './api';
import { clockState, isConfirmedLegalStatus, splitDuration } from './clock';
import { CertificatesPage } from './CertificatesPage';
import { MtplTab } from './MtplTab';

vi.setConfig({ testTimeout: 60_000 });

const claimId = 'c1a10000-1111-4222-8333-000000000001';
const insuredId = '01a11800-5123-72da-8f3c-f5bda39e1cb0';
const exposureId = 'e0000000-1111-4222-8333-000000000001';
const offerId = 'f0000000-1111-4222-8333-000000000001';
const payClock = 'a0000000-1111-4222-8333-000000000002';
const offerClock = 'a0000000-1111-4222-8333-000000000001';
const now = Date.parse('2026-11-10T12:00:00Z');
const slow = { timeout: 20_000 };

function claimWith(clocks: ExposureClockView[], kind = 'MTPL_PD'): ClaimView {
  return {
    summary: {
      claimId,
      claimNumber: 'CLM000000003',
      policyId: '0f0f0f0f-1111-4222-8333-444444444444',
      policyNumber: 'POL000000021',
      insuredPartyId: insuredId,
      status: 'OPEN',
      recordVersion: 3,
    },
    exposures: [
      {
        exposureId,
        exposureNumber: 'CLM000000003-02',
        kind,
        coverageCode: 'MTPL-PD',
        status: 'OPEN',
        statutoryClocks: clocks,
      },
    ],
    claimants: [],
    incidents: [],
  } as unknown as ClaimView;
}

const offer = (over: Partial<StatutoryOfferView> = {}): StatutoryOfferView => ({
  offerId,
  claimId,
  exposureId,
  kind: 'REASONED_OFFER',
  status: 'ISSUED',
  amount: { amount: '1200.00', currency: 'EUR' },
  issuedAt: '2026-11-08T09:00:00Z',
  deliveredAt: '2026-11-08T09:00:00Z',
  deliveryEvidenceId: 'd0000000-1111-4222-8333-000000000009',
  documentId: null,
  clockLegalStatus: 'UNVERIFIED',
  paymentClockId: payClock,
  repairClockId: null,
  recordVersion: 1,
  ...over,
});

function routes(items: StatutoryOfferView[], extra: MockRoute[] = []): MockRoute[] {
  return [
    ...extra,
    {
      method: 'GET',
      path: `/api/clm/v1/claims/${claimId}/statutory-offers`,
      respond: () => ({ body: { items, nextCursor: null } }),
    },
    {
      method: 'GET',
      path: '/api/clm/v1/certificates',
      respond: () => ({ body: { items: [], nextCursor: null } }),
    },
  ];
}

const tab = (claim: ClaimView) =>
  renderScreen(<MtplTab claim={claim} now={now} />, {
    path: '/claims/:claimId',
    url: `/claims/${claimId}`,
  });

describe('clock states', () => {
  it('maps CMP status and deadline to running, due soon, breached and met', () => {
    const at = (h: number) => new Date(now + h * 3_600_000).toISOString();
    expect(clockState({ status: 'RUNNING', deadline: at(72) }, now)).toBe('running');
    expect(clockState({ status: 'RUNNING', deadline: at(5) }, now)).toBe('dueSoon');
    expect(clockState({ status: 'WARNED', deadline: at(100) }, now)).toBe('dueSoon');
    expect(clockState({ status: 'RUNNING', deadline: at(-1) }, now)).toBe('breached');
    expect(clockState({ status: 'BREACHED', deadline: at(100) }, now)).toBe('breached');
    expect(clockState({ status: 'MET', deadline: at(-100) }, now)).toBe('met');
    expect(splitDuration(90 * 60_000)).toEqual({ days: 0, hours: 1, minutes: 30 });
    expect(isConfirmedLegalStatus('Unverified')).toBe(false);
    expect(isConfirmedLegalStatus('Settled')).toBe(true);
  });
});

describe('MTPL tab', () => {
  it('shows the offer timeline with a running payment clock and the Unverified legal status', async () => {
    mockApi(routes([offer()]));
    const clocks: ExposureClockView[] = [
      {
        instanceId: offerClock,
        clockCode: 'CLM_MTPL_OFFER',
        status: 'MET',
        deadline: '2026-11-09T09:00:00Z',
      },
      {
        instanceId: payClock,
        clockCode: 'CLM_MTPL_PAYMENT',
        status: 'RUNNING',
        deadline: '2026-11-18T09:00:00Z',
      },
    ];
    tab(claimWith(clocks));
    const card = await screen.findByTestId('mtpl-CLM000000003-02', {}, slow);
    expect(await within(card).findByText('Αιτιολογημένη προσφορά', {}, slow)).toBeInTheDocument();
    expect(within(card).getByTestId(`clock-${payClock}`)).toHaveAttribute('data-state', 'running');
    expect(within(card).getByTestId(`clock-${offerClock}`)).toHaveAttribute('data-state', 'met');
    expect(within(card).getAllByText('Μη επαληθευμένη').length).toBeGreaterThan(0);
    expect(within(card).getByText('Μη επαληθευμένη τιμή προθεσμίας')).toBeInTheDocument();
    expect(within(card).getByRole('button', { name: 'Καταγραφή αποδοχής' })).toBeInTheDocument();
    await expectNoA11yViolations();
  });

  it('shows a breached payment clock', async () => {
    mockApi(routes([offer({ clockLegalStatus: 'Settled' })]));
    tab(
      claimWith([
        {
          instanceId: payClock,
          clockCode: 'CLM_MTPL_PAYMENT',
          status: 'BREACHED',
          deadline: '2026-11-09T09:00:00Z',
        },
      ]),
    );
    const card = await screen.findByTestId('mtpl-CLM000000003-02', {}, slow);
    expect(await within(card).findByTestId(`clock-${payClock}`, {}, slow)).toHaveAttribute(
      'data-state',
      'breached',
    );
    expect(within(card).queryByText('Μη επαληθευμένη τιμή προθεσμίας')).not.toBeInTheDocument();
  });

  it('shows the empty state without a third-party exposure', async () => {
    mockApi(routes([]));
    tab(claimWith([], 'OWN_DAMAGE'));
    expect(await screen.findByText('Καμία έκθεση MTPL τρίτου', {}, slow)).toBeInTheDocument();
  });

  it('shows the forbidden problem when the offers are refused', async () => {
    mockApi([
      {
        method: 'GET',
        path: `/api/clm/v1/claims/${claimId}/statutory-offers`,
        respond: () => problem(403, 'PLT-ERR-FORBIDDEN', 'Δεν έχετε δικαίωμα'),
      },
      {
        method: 'GET',
        path: '/api/clm/v1/certificates',
        respond: () => ({ body: { items: [], nextCursor: null } }),
      },
    ]);
    tab(claimWith([]));
    expect(await screen.findByText('Δεν έχετε δικαίωμα', {}, slow)).toBeInTheDocument();
  });
});

describe('certificates worklist', () => {
  it('shows an empty list and an assembled certificate with the unverified look-back', async () => {
    const cert = {
      certificateId: 'b0000000-1111-4222-8333-000000000001',
      certificateNumber: null,
      requesterPartyId: insuredId,
      policyNumbers: [],
      periodFrom: '2021-11-10',
      periodTo: '2026-11-10',
      lookbackYears: 5,
      legalStatus: 'Unverified',
      status: 'ASSEMBLED',
      claims: [
        {
          claimNumber: 'CLM000000001',
          policyNumber: 'POL000000021',
          lossDate: '2026-10-05',
          lossCause: 'COLLISION',
          status: 'OPEN',
        },
      ],
      recordVersion: 2,
    };
    mockApi([
      {
        method: 'GET',
        path: '/api/clm/v1/certificates',
        respond: () => ({ body: { items: [cert], nextCursor: null } }),
      },
    ]);
    renderScreen(<CertificatesPage />, {
      path: '/claims/certificates',
      url: '/claims/certificates',
    });
    const card = await screen.findByTestId(`certificate-${cert.certificateId}`, {}, slow);
    expect(within(card).getByText('Μη επαληθευμένη αναδρομή')).toBeInTheDocument();
    expect(within(card).getByRole('button', { name: 'Έκδοση' })).toBeInTheDocument();
    expect(await within(card).findByText('CLM000000001', {}, slow)).toBeInTheDocument();
  });
});
