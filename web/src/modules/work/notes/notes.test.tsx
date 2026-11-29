import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { expectNoA11yViolations } from '../../../test/axe';
import { mockApi, renderScreen } from '../../../test/mockApi';
import type { Note } from './api';
import { NotesPanel } from './NotesPanel';

vi.setConfig({ testTimeout: 30_000 });

function signInAs(id: string, roles: string[]) {
  sessionStorage.setItem(
    'coreins.devSession',
    JSON.stringify({
      accessToken: 'test-token',
      expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id, name: 'Dev User (synthetic)', roles },
    }),
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

const note = (over: Partial<Note>): Note => ({
  id: 'n-1',
  objectRef: 'CLM/Claim/c-1',
  visibility: 'STAFF',
  body: 'Ο πελάτης ζήτησε επανάκληση.',
  version: 1,
  createdBy: 'dev:claims',
  createdAt: '2026-11-28T10:00:00Z',
  updatedAt: '2026-11-28T10:00:00Z',
  edited: false,
  deleted: false,
  deletedAt: null,
  deletedBy: null,
  deleteReason: null,
  recordVersion: 1,
  canEdit: true,
  canDelete: true,
  ...over,
});

const page = (notes: Note[]) => ({
  items: notes.map((n) => ({ note: n })),
  nextCursor: null,
  limit: 25,
});

const panel = <NotesPanel subjectModule="CLM" subjectType="Claim" subjectId="c-1" />;

describe('NotesPanel', () => {
  it('lists the notes of the object and adds one with an idempotency key', async () => {
    signInAs('claims', ['Staff.ClaimsHandler']);
    const user = userEvent.setup();
    const api = mockApi([
      {
        method: 'GET',
        path: '/api/wrk/v1/notes',
        respond: () => ({ body: page([note({ edited: true, version: 2 })]) }),
      },
      {
        method: 'POST',
        path: '/api/wrk/v1/notes',
        respond: () => ({ status: 201, body: { note: note({ id: 'n-2' }) } }),
      },
    ]);
    renderScreen(panel, { path: '/', url: '/' });

    expect(await screen.findByText('Ο πελάτης ζήτησε επανάκληση.')).toBeInTheDocument();
    expect(api.callsTo('GET', '/api/wrk/v1/notes')[0]?.url.searchParams.get('objectRef')).toBe(
      'CLM/Claim/c-1',
    );
    // A handler has no export.
    expect(screen.queryByRole('button', { name: 'Εξαγωγή CSV' })).toBeNull();
    await expectNoA11yViolations();

    await user.type(screen.getByRole('textbox', { name: /Νέα σημείωση/ }), 'Νέα ενημέρωση');
    await user.click(screen.getByRole('button', { name: 'Προσθήκη σημείωσης' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/wrk/v1/notes')).toHaveLength(1);
    });
    const post = api.callsTo('POST', '/api/wrk/v1/notes')[0];
    expect(post?.body).toEqual({
      objectRef: 'CLM/Claim/c-1',
      body: 'Νέα ενημέρωση',
      visibility: 'STAFF',
    });
    expect(post?.headers.get('Idempotency-Key')).toBeTruthy();
  });

  it('asks a manager for a reason before deleting a colleague note', async () => {
    signInAs('claimsmgr', ['Staff.ClaimsManager']);
    const user = userEvent.setup();
    const api = mockApi([
      { method: 'GET', path: '/api/wrk/v1/notes', respond: () => ({ body: page([note({})]) }) },
      {
        method: 'POST',
        path: '/api/wrk/v1/notes/delete',
        respond: () => ({ body: { note: note({ deleted: true }) } }),
      },
    ]);
    renderScreen(panel, { path: '/', url: '/' });

    await screen.findByText('Ο πελάτης ζήτησε επανάκληση.');
    expect(screen.getByRole('button', { name: 'Εξαγωγή CSV' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Διαγραφή' }));
    await user.click(await screen.findByRole('button', { name: 'Διαγραφή σημείωσης' }));
    expect(api.callsTo('POST', '/api/wrk/v1/notes/delete')).toHaveLength(0);

    await user.type(screen.getByRole('textbox', { name: /Αιτιολογία/ }), 'Λάθος φάκελος');
    await user.click(screen.getByRole('button', { name: 'Διαγραφή σημείωσης' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/wrk/v1/notes/delete')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/wrk/v1/notes/delete')[0]?.body).toEqual({
      id: 'n-1',
      reason: 'Λάθος φάκελος',
    });
  });

  it('searches with the search operation once text is typed', async () => {
    signInAs('claims', ['Staff.ClaimsHandler']);
    const user = userEvent.setup();
    const api = mockApi([
      { method: 'GET', path: '/api/wrk/v1/notes', respond: () => ({ body: page([note({})]) }) },
      {
        method: 'GET',
        path: '/api/wrk/v1/notes/search',
        respond: () => ({ body: page([]) }),
      },
    ]);
    renderScreen(panel, { path: '/', url: '/' });

    await screen.findByText('Ο πελάτης ζήτησε επανάκληση.');
    await user.type(screen.getByRole('searchbox', { name: 'Αναζήτηση σημειώσεων' }), 'επανακληση');
    expect(await screen.findByText('Δεν βρέθηκαν σημειώσεις')).toBeInTheDocument();
    expect(api.callsTo('GET', '/api/wrk/v1/notes/search')[0]?.url.searchParams.get('q')).toBe(
      'επανακληση',
    );
  });

  it('renders nothing for roles without note permissions', () => {
    signInAs('customer', ['Customer.Portal']);
    const api = mockApi([]);
    renderScreen(panel, { path: '/', url: '/' });
    expect(screen.queryByRole('region')).toBeNull();
    expect(api.calls).toHaveLength(0);
  });
});
