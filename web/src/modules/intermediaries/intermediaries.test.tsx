import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import i18n from '../../i18n';
import { mockApi, problem, renderScreen, type MockRoute } from '../../test/mockApi';
import { IntermediariesPage } from './IntermediariesPage';
import { IntermediaryViewPage } from './IntermediaryViewPage';

beforeEach(async () => {
  await i18n.changeLanguage('en');
});

afterEach(() => {
  vi.unstubAllGlobals();
});

const id = '01a11800-5123-72da-8f3c-f5bda39e1cb0';
const view = (over: Record<string, unknown> = {}) => ({
  intermediaryId: id,
  partyId: '01a11800-5123-72da-8f3c-f5bda39e1cb1',
  partyNumber: 'P000000042',
  name: 'Papadopoulos Insurance',
  intermediaryType: 'INSURANCE_AGENT',
  status: 'ACTIVE',
  registerNumber: 'REG-1',
  registerStatus: 'ACTIVE',
  producerCode: 'PC-000012',
  producerCodeStatus: 'ACTIVE',
  authorities: {
    collectPremium: true,
    issueCoverNotes: false,
    bindWithinAuthority: true,
    serviceOnly: false,
  },
  validFrom: '2026-01-01',
  recordVersion: 3,
  parentIntermediaryId: null,
  cpdStatus: 'AT_RISK',
  ...over,
});

const searchRoute = (items: unknown[]): MockRoute => ({
  method: 'POST',
  path: '/api/pty/v1/producer-codes/search',
  respond: () => ({ body: { items, nextCursor: null, limit: 200 } }),
});
const getRoute = (respond: MockRoute['respond']): MockRoute => ({
  method: 'GET',
  path: `/api/pty/v1/intermediaries/${id}`,
  respond,
});

describe('intermediaries list', () => {
  it('lists producer codes and filters by status', async () => {
    mockApi([
      searchRoute([
        {
          producerCode: 'PC-000012',
          status: 'ACTIVE',
          intermediaryId: id,
          intermediaryName: 'Papadopoulos Insurance',
          intermediaryType: 'INSURANCE_AGENT',
          intermediaryStatus: 'ACTIVE',
        },
        {
          producerCode: 'PC-000013',
          status: 'SUSPENDED',
          intermediaryId: 'x',
          intermediaryName: 'Nikolaou Brokers',
          intermediaryType: 'INSURANCE_BROKER',
          intermediaryStatus: 'SUSPENDED',
        },
      ]),
    ]);
    const { user } = renderScreen(<IntermediariesPage />, {
      path: '/intermediaries',
      url: '/intermediaries',
    });
    expect(await screen.findByText('Papadopoulos Insurance')).toBeInTheDocument();
    expect(screen.getByText('Nikolaou Brokers')).toBeInTheDocument();
    const [filter] = screen.getAllByRole('button', { name: /All statuses/ });
    if (!filter) throw new Error('status filter missing');
    await user.click(filter);
    await user.click(await screen.findByRole('option', { name: 'Suspended' }));
    await waitFor(() => {
      expect(screen.queryByText('Papadopoulos Insurance')).not.toBeInTheDocument();
    });
    expect(screen.getByText('Nikolaou Brokers')).toBeInTheDocument();
  });

  it('shows a permission message on 403', async () => {
    mockApi([{ ...searchRoute([]), respond: () => ({ status: 403, body: undefined }) }]);
    renderScreen(<IntermediariesPage />, { path: '/intermediaries', url: '/intermediaries' });
    expect(await screen.findByText(/permission/i)).toBeInTheDocument();
  });
});

describe('intermediary file', () => {
  const render = () =>
    renderScreen(<IntermediaryViewPage />, {
      path: '/intermediaries/:intermediaryId',
      url: `/intermediaries/${id}`,
    });

  it('shows register data and CPD status', async () => {
    mockApi([getRoute(() => ({ body: { intermediary: view() } }))]);
    render();
    expect(await screen.findByRole('heading', { name: 'Papadopoulos Insurance' })).toBeVisible();
    expect(screen.getByText('REG-1')).toBeInTheDocument();
    expect(screen.getByText('CPD at risk')).toBeInTheDocument();
  });

  it('terminates with a reason after the confirm dialog and sends the record version', async () => {
    const terminated = view({
      status: 'TERMINATED',
      producerCodeStatus: 'TERMINATED',
      recordVersion: 4,
    });
    const api = mockApi([
      getRoute(() => ({ body: { intermediary: view() } })),
      {
        method: 'POST',
        path: '/api/pty/v1/intermediaries/terminate',
        respond: () => ({
          body: { intermediary: terminated, terminatedProducerCodes: ['PC-000012'] },
        }),
      },
    ]);
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: 'Terminate' }));
    const dialog = await screen.findByRole('alertdialog');
    // A reason is required: submitting empty sends nothing.
    await user.click(within(dialog).getByRole('button', { name: 'Terminate' }));
    expect(await within(dialog).findByText('Enter a reason.')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/pty/v1/intermediaries/terminate')).toHaveLength(0);
    await user.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Licence withdrawn');
    await user.click(within(dialog).getByRole('button', { name: 'Terminate' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/pty/v1/intermediaries/terminate')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/pty/v1/intermediaries/terminate')[0]?.body).toMatchObject({
      intermediaryId: id,
      expectedRecordVersion: 3,
      reason: 'Licence withdrawn',
    });
    await waitFor(() => {
      expect(screen.queryByRole('button', { name: 'Terminate' })).not.toBeInTheDocument();
    });
  });

  it('shows the API problem inside the suspend dialog', async () => {
    mockApi([
      getRoute(() => ({ body: { intermediary: view() } })),
      {
        method: 'POST',
        path: '/api/pty/v1/intermediaries/suspend',
        respond: () => problem(409, 'PTY-ERR-STALE', 'Changed meanwhile'),
      },
    ]);
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: 'Suspend' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Review');
    await user.click(within(dialog).getByRole('button', { name: 'Suspend' }));
    expect(await within(dialog).findByRole('alert')).toBeInTheDocument();
  });

  it('shows not found and forbidden states', async () => {
    mockApi([getRoute(() => problem(404, 'PTY-ERR-NOT-FOUND', 'Not found'))]);
    render();
    expect(await screen.findByText('This intermediary does not exist.')).toBeInTheDocument();
  });

  it('shows a permission message on 403', async () => {
    mockApi([getRoute(() => ({ status: 403, body: undefined }))]);
    render();
    expect(await screen.findByText(/permission/i)).toBeInTheDocument();
  });
});
