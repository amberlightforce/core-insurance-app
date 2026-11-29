import { screen, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import i18n from '../../../i18n';
import { expectNoA11yViolations } from '../../../test/axe';
import { mockApi, problem, renderScreen, type MockRoute } from '../../../test/mockApi';
import { ReleasesPage } from './ReleasesPage';

vi.mock('../../../dev-auth/devAuth', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../../dev-auth/devAuth')>()),
  useDevSession: () => ({
    user: { id: 'a', actorKey: 'USER:dev:a', name: 'Admin', roles: ['Platform.Admin'] },
  }),
}));
vi.setConfig({ testTimeout: 60_000 });

beforeEach(async () => {
  await i18n.changeLanguage('en');
});

const hash = 'a'.repeat(64);
const changeSetId = '11111111-2222-4333-8444-555555555555';
const requestId = 'aaaaaaaa-1111-4222-8333-000000000001';
const fallbackId = 'bbbbbbbb-1111-4222-8333-000000000002';

const approval = (type: string, objectId: string, extra: Record<string, unknown> = {}) => ({
  request: {
    requestId,
    type,
    objectRef: { module: 'PFC', type: 'Release', id: objectId },
    payloadHash: hash,
    status: 'PendingApproval',
    maker: { kind: 'USER', id: 'author' },
    authority: { type: 'PFC.RELEASE', codes: { productLine: 'MOTOR', jurisdiction: 'GR' } },
    referralRole: 'Platform.DesignAuthority',
    reason: 'Release of MOTOR-GR 1.3.',
    diff: { changeSetId },
    requestedAt: '2026-11-20T09:00:00Z',
    version: 1,
    ...extra,
  },
});

const version = (v: string) => ({
  version: v,
  status: 'LOCKED',
  isAbstract: false,
  channels: ['DIRECT'],
  contractCurrency: 'EUR',
  newBusinessFrom: '2025-01-01',
  newBusinessTo: null,
  renewalFrom: '2025-01-01',
  renewalTo: null,
  artefactHash: hash,
  fallbackOfVersion: null,
  replacesVersion: null,
});
const product = {
  code: 'MOTOR-GR',
  jurisdiction: 'GR',
  lineCode: 'MOTOR',
  lineFamily: 'MOTOR',
  name: { el: 'Αυτοκίνητο', en: 'Motor' },
  productType: 'PERSONAL',
  customerType: 'RETAIL',
  versions: [version('1.2'), version('1.1')],
};

const base = (approvals: unknown[]): MockRoute[] => [
  {
    method: 'GET',
    path: '/api/plt/v1/approval',
    respond: () => ({ body: { items: approvals, nextCursor: null } }),
  },
  {
    method: 'GET',
    path: '/api/pfc/v1/products',
    respond: () => ({ body: { items: [product], nextCursor: null } }),
  },
  {
    method: 'GET',
    path: '/api/pfc/v1/product-versions/diff',
    respond: () => ({
      body: {
        product: 'MOTOR-GR',
        from: '1.1',
        to: '1.2',
        total: 1,
        groups: [
          {
            area: 'coverages',
            entries: [{ class: 'ADDED', path: '/coverages[GLASS]', code: 'GLASS' }],
          },
        ],
      },
    }),
  },
];

const render = (url: string) => renderScreen(<ReleasesPage />, { path: '/products/releases', url });

describe('release review', () => {
  it('lists the release waiting for sign-off, the windows notice and the diff', async () => {
    mockApi(
      base([
        approval('PFC.Release', 'cccccccc-1111-4222-8333-000000000003'),
        approval('PFC.Fallback', fallbackId),
      ]),
    );
    const { user, container } = render('/products/releases');
    const grid = await screen.findByRole('grid', { name: 'Releases waiting for sign-off' });
    expect(within(grid).getByText('MOTOR-GR')).toBeInTheDocument();
    expect(within(grid).queryByText('Fall-back')).not.toBeInTheDocument();
    expect(screen.getByText('Release windows are not part of the approval')).toBeInTheDocument();
    await expectNoA11yViolations(container);
    await user.click(screen.getByRole('button', { name: 'Review' }));
    expect(await screen.findByText('GLASS')).toBeInTheDocument();
  });

  it('shows the maker-checker refusal in place', async () => {
    const api = mockApi([
      ...base([approval('PFC.Release', 'cccccccc-1111-4222-8333-000000000003')]),
      {
        method: 'POST',
        path: '/api/pfc/v1/product-versions/sign-off',
        respond: () =>
          problem(403, 'PLT-ERR-SELF-APPROVAL', 'Self approval', 'The submitter cannot sign off.'),
      },
    ]);
    const { user } = render('/products/releases');
    await user.click(await screen.findByRole('button', { name: 'Review' }));
    await user.click(await screen.findByRole('button', { name: 'Approve release' }));
    expect(
      await screen.findByText(/You cannot approve a request you submitted yourself/),
    ).toBeInTheDocument();
    const [call] = api.callsTo('POST', '/api/pfc/v1/product-versions/sign-off');
    expect(call?.body).toEqual({ changeSetId, decision: 'APPROVE', comment: '' });
    expect(call?.headers.get('Idempotency-Key')).toMatch(/^[0-9a-f-]{36}$/);
  });
});

describe('release workbench', () => {
  it('shows the overlap refusal when scheduling', async () => {
    mockApi([
      ...base([]),
      {
        method: 'POST',
        path: '/api/pfc/v1/product-versions/schedule',
        respond: () =>
          problem(
            409,
            'PFC-ERR-WINDOW-OVERLAP',
            'Windows overlap',
            'Locked version 1.2 already covers part of the new-business window.',
          ),
      },
    ]);
    const { user } = render(`/products/releases?tab=release&changeSet=${changeSetId}`);
    await user.click(await screen.findByRole('button', { name: 'Schedule' }));
    await user.type(await screen.findByRole('textbox', { name: /Reason/ }), 'Planned release');
    await user.click(screen.getByRole('button', { name: 'Schedule release' }));
    expect(
      await screen.findByText(/already covers part of the new-business window/),
    ).toBeInTheDocument();
    expect(screen.getByText('Release windows are not part of the approval')).toBeInTheDocument();
  });
});

describe('emergency fall-back', () => {
  it('approves a pending fall-back', async () => {
    const api = mockApi([
      ...base([approval('PFC.Fallback', fallbackId, { reason: 'Wrong premium in 1.2 rating' })]),
      {
        method: 'POST',
        path: '/api/pfc/v1/product-versions/decide-fallback',
        respond: () => ({
          body: {
            fallback: {
              fallbackId,
              productCode: 'MOTOR-GR',
              defectiveVersion: '1.2',
              newVersion: '1.3',
              status: 'APPLIED',
              reason: 'Wrong premium in 1.2 rating',
              requestedBy: 'author',
              decidedBy: 'checker',
              approvalRequestId: requestId,
              decidedAt: '2026-11-21T09:00:00Z',
            },
          },
        }),
      },
    ]);
    const { user } = render('/products/releases?tab=fallback');
    await user.click(await screen.findByRole('button', { name: 'Decide' }));
    await user.click(await screen.findByRole('button', { name: 'Approve fall-back' }));
    await vi.waitFor(() => {
      expect(api.callsTo('POST', '/api/pfc/v1/product-versions/decide-fallback')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/pfc/v1/product-versions/decide-fallback')[0]?.body).toEqual({
      fallbackId,
      decision: 'APPROVE',
      reason: '',
    });
  });
});
