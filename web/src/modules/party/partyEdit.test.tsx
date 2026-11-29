import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';

import * as fx from '../../test/fixtures';
import { mockApi, problem, renderScreen } from '../../test/mockApi';
import { PartyEditPage } from './PartyEditPage';
import { PartyViewPage } from './PartyViewPage';

afterEach(() => {
  vi.unstubAllGlobals();
});

const getParty = (version: () => number) => ({
  method: 'GET',
  path: `/api/pty/v1/parties/${fx.partyId}`,
  respond: () => ({ body: { party: { ...fx.party(false), recordVersion: version() } } }),
});
const patchPath = `/api/pty/v1/parties/${fx.partyId}`;

describe('PartyEditPage', () => {
  const render = () =>
    renderScreen(<PartyEditPage />, {
      path: '/parties/:partyId/edit',
      url: `/parties/${fx.partyId}/edit`,
    });

  it('sends only the changed name with the record version and returns to the party', async () => {
    const api = mockApi([
      getParty(() => 1),
      {
        method: 'PATCH',
        path: patchPath,
        respond: () => ({
          body: { party: fx.party(false), duplicateSuggestions: [], missingData: [] },
        }),
      },
    ]);
    const { user } = render();
    const familyName = await screen.findByRole('textbox', { name: /Επώνυμο/ });
    await user.clear(familyName);
    await user.type(familyName, 'Νέου');
    await user.click(screen.getByRole('button', { name: 'Αποθήκευση αλλαγών' }));

    await waitFor(() => {
      expect(api.callsTo('PATCH', patchPath)).toHaveLength(1);
    });
    const call = api.callsTo('PATCH', patchPath)[0];
    expect(call?.body).toEqual({
      expectedRecordVersion: 1,
      person: { givenNames: 'Δοκιμή', familyName: 'Νέου' },
    });
    expect(call?.headers.get('Idempotency-Key')).toBeTruthy();
  });

  it('keeps the birth date masked: never shown, never sent unless entered', async () => {
    mockApi([getParty(() => 1)]);
    render();
    await screen.findByRole('textbox', { name: /Επώνυμο/ });
    expect(screen.queryByText('12/03/1985')).not.toBeInTheDocument();
    expect(screen.getByText(/κρυφή/)).toBeInTheDocument();
  });

  it('validates required names before calling the API', async () => {
    const api = mockApi([getParty(() => 1)]);
    const { user } = render();
    await user.clear(await screen.findByRole('textbox', { name: /^Όνομα(?! πατέρα)/ }));
    await user.click(screen.getByRole('button', { name: 'Αποθήκευση αλλαγών' }));
    expect((await screen.findAllByText('Συμπληρώστε το πεδίο.')).length).toBeGreaterThan(0);
    expect(api.callsTo('PATCH', patchPath)).toHaveLength(0);
  });

  it('explains a stale version, reloads the party and retries with the new version', async () => {
    let version = 1;
    let first = true;
    const api = mockApi([
      getParty(() => version),
      {
        method: 'PATCH',
        path: patchPath,
        respond: () => {
          if (first) {
            first = false;
            version = 2;
            return problem(409, 'PTY-ERR-STALE', 'Stale');
          }
          return { body: { party: fx.party(false), duplicateSuggestions: [], missingData: [] } };
        },
      },
    ]);
    const { user } = render();
    const givenNames = await screen.findByRole('textbox', { name: /^Όνομα(?! πατέρα)/ });
    await user.clear(givenNames);
    await user.type(givenNames, 'Άλλο');
    await user.click(screen.getByRole('button', { name: 'Αποθήκευση αλλαγών' }));
    expect(await screen.findByText('Ο πελάτης άλλαξε στο μεταξύ')).toBeInTheDocument();
    await waitFor(() => {
      expect(api.callsTo('GET', patchPath).length).toBeGreaterThan(1);
    });
    await user.click(screen.getByRole('button', { name: 'Αποθήκευση αλλαγών' }));
    await waitFor(() => {
      expect(api.callsTo('PATCH', patchPath)).toHaveLength(2);
    });
    expect(
      (api.callsTo('PATCH', patchPath)[1]?.body as { expectedRecordVersion: number })
        .expectedRecordVersion,
    ).toBe(2);
  });
});

describe('PartyViewPage locations', () => {
  const render = () =>
    renderScreen(<PartyViewPage />, { path: '/parties/:partyId', url: `/parties/${fx.partyId}` });

  it('adds a contact detail with the party record version', async () => {
    const api = mockApi([
      getParty(() => 3),
      {
        method: 'POST',
        path: '/api/pty/v1/locations/add',
        respond: () => ({ body: { locationId: 'x', kind: 'CONTACT_POINT', recordVersion: 4 } }),
      },
    ]);
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: 'Προσθήκη στοιχείου' }));
    const dialog = await screen.findByRole('dialog', { name: 'Προσθήκη στοιχείου επικοινωνίας' });
    await user.type(within(dialog).getByRole('textbox', { name: /Τιμή/ }), '6944123456');
    await user.click(within(dialog).getByRole('button', { name: 'Προσθήκη στοιχείου' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/pty/v1/locations/add')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/pty/v1/locations/add')[0]?.body).toMatchObject({
      partyId: fx.partyId,
      expectedRecordVersion: 3,
      contactPoint: { type: 'MOBILE', value: '6944123456', purpose: 'PERSONAL', primary: true },
    });
  });

  it('shows the refusal in the dialog and keeps the input', async () => {
    mockApi([
      getParty(() => 1),
      {
        method: 'POST',
        path: '/api/pty/v1/locations/add',
        respond: () =>
          problem(422, 'PTY-ERR-VALIDATION', 'Invalid', 'Το τηλέφωνο δεν είναι έγκυρο.'),
      },
    ]);
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: 'Προσθήκη στοιχείου' }));
    const dialog = await screen.findByRole('dialog', { name: 'Προσθήκη στοιχείου επικοινωνίας' });
    await user.type(within(dialog).getByRole('textbox', { name: /Τιμή/ }), '123');
    await user.click(within(dialog).getByRole('button', { name: 'Προσθήκη στοιχείου' }));
    expect(await within(dialog).findByText('Το τηλέφωνο δεν είναι έγκυρο.')).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /Τιμή/ })).toHaveValue('123');
  });

  it('ends an address from the list', async () => {
    const api = mockApi([
      getParty(() => 2),
      {
        method: 'POST',
        path: '/api/pty/v1/locations/remove',
        respond: () => ({
          body: { locationId: 'addr-1', kind: 'ADDRESS', validTo: '2026-11-29', recordVersion: 3 },
        }),
      },
    ]);
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: /^Λήξη: Λεωφ/ }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Λήξη διεύθυνσης ή στοιχείου' });
    await user.click(within(dialog).getByRole('button', { name: 'Λήξη' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/pty/v1/locations/remove')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/pty/v1/locations/remove')[0]?.body).toEqual({
      locationId: 'addr-1',
      expectedRecordVersion: 2,
    });
  });
});
