import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import i18n from '../../../i18n';
import { mockApi, renderScreen } from '../../../test/mockApi';
import { InboundPage } from './InboundPage';

vi.setConfig({ testTimeout: 60_000 });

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

const doc = (over: Record<string, unknown> = {}) => ({
  id: 'doc-1',
  envelopeId: 'env-1',
  inboundNumber: 'INB-000001',
  fileName: 'claim-form.pdf',
  contentType: 'application/pdf',
  sizeBytes: 2048,
  contentHash: 'abc123',
  state: 'CLEAN',
  scanVerdict: 'CLEAN',
  scanner: 'stub',
  channel: 'STAFF_UPLOAD',
  keyedData: {},
  sender: {},
  legalHold: false,
  redacted: false,
  createdBy: 'dev',
  createdAt: '2026-11-29T09:00:00Z',
  updatedAt: '2026-11-29T09:00:00Z',
  recordVersion: 1,
  ...over,
});

const routes = (documents: ReturnType<typeof doc>[]) => [
  {
    method: 'GET' as const,
    path: '/api/wrk/v1/inbound-documents',
    respond: () => ({
      body: { items: documents.map((document) => ({ document })), nextCursor: null, limit: 25 },
    }),
  },
  ...documents.map((d) => ({
    method: 'GET' as const,
    path: `/api/wrk/v1/inbound-documents/${d.id}`,
    respond: () => ({ body: { document: d } }),
  })),
];

describe('Inbound documents', () => {
  it('lists the queue and rejects a document with a reason', async () => {
    signInAs(['Staff.ClaimsHandler']);
    const api = mockApi([
      ...routes([doc()]),
      {
        method: 'POST',
        path: '/api/wrk/v1/inbound-documents/reject',
        respond: () => ({ body: { document: doc({ state: 'REJECTED' }) } }),
      },
    ]);
    const { user } = renderScreen(<InboundPage />, { path: '/work/inbound', url: '/work/inbound' });

    await user.click(await screen.findByText('INB-000001'));
    expect(await screen.findByRole('button', { name: 'Key and verify' })).toBeEnabled();
    // Redact and export are manager commands.
    expect(screen.queryByRole('button', { name: 'Redact' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Export CSV' })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Reject' }));
    const dialog = await screen.findByRole('alertdialog');
    await user.click(within(dialog).getByRole('button', { name: 'Reject' }));
    expect(await within(dialog).findByText('Enter a reason.')).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Not ours');
    await user.click(within(dialog).getByRole('button', { name: 'Reject' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/wrk/v1/inbound-documents/reject')).toHaveLength(1);
    });
    const call = api.callsTo('POST', '/api/wrk/v1/inbound-documents/reject')[0];
    expect(call?.body).toEqual({ id: 'doc-1', reason: 'Not ours' });
    expect(call?.headers.get('Idempotency-Key')).toBeTruthy();
  });

  it('shows an infected file as malware and offers no keying', async () => {
    signInAs(['Staff.UnderwritingManager']);
    mockApi(
      routes([doc({ state: 'INFECTED', scanVerdict: 'INFECTED', scanSignature: 'Eicar-Test' })]),
    );
    const { user } = renderScreen(<InboundPage />, { path: '/work/inbound', url: '/work/inbound' });

    await user.click(await screen.findByText('INB-000001'));
    expect(await screen.findByText('Malware found')).toBeInTheDocument();
    expect(screen.getByText(/Eicar-Test/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Key and verify' })).toBeDisabled();
    // Managers see redact and export.
    expect(screen.getByRole('button', { name: 'Export CSV' })).toBeInTheDocument();
  });

  it('keys and verifies a clean document linked to a claim', async () => {
    signInAs(['Staff.ClaimsHandler']);
    const claimId = '3f2b8c1e-5a4d-4e7b-9c1a-0d2e3f4a5b6c';
    const api = mockApi([
      ...routes([doc()]),
      {
        method: 'POST',
        path: '/api/wrk/v1/inbound-documents/verify',
        respond: () => ({ body: { document: doc({ state: 'VERIFIED' }) } }),
      },
    ]);
    const { user } = renderScreen(<InboundPage />, { path: '/work/inbound', url: '/work/inbound' });

    await user.click(await screen.findByText('INB-000001'));
    await user.click(await screen.findByRole('button', { name: 'Key and verify' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Verify' }));
    expect(await within(dialog).findByText('Choose a document class.')).toBeInTheDocument();

    await user.click(within(dialog).getByRole('button', { name: /Document class/ }));
    await user.click(await screen.findByRole('option', { name: 'Claim form' }));
    await user.click(within(dialog).getByRole('button', { name: /Link to/ }));
    await user.click(await screen.findByRole('option', { name: 'Claim' }));
    await user.type(within(dialog).getByRole('textbox', { name: /Claim id/ }), claimId);
    await user.click(within(dialog).getByRole('button', { name: 'Use' }));
    await user.type(within(dialog).getByRole('textbox', { name: /Reference number/ }), 'CLM-77');
    await user.click(within(dialog).getByRole('button', { name: 'Verify' }));

    await waitFor(() => {
      expect(api.callsTo('POST', '/api/wrk/v1/inbound-documents/verify')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/wrk/v1/inbound-documents/verify')[0]?.body).toEqual({
      id: 'doc-1',
      documentClass: 'CLAIM_FORM',
      data: { referenceNumber: 'CLM-77' },
      objectRef: `CLM/Claim/${claimId}`,
      recordVersion: 1,
    });
  });
});
