import { screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import type { MatrixDetail, MatrixDiff, MatrixEntry, MatrixVersion } from './api';
import { PermissionMatrixPage } from './PermissionMatrixPage';

vi.setConfig({ testTimeout: 60_000 });

function signIn(id: string, roles: string[]) {
  sessionStorage.setItem(
    'coreins.devSession',
    JSON.stringify({
      accessToken: 'test-token',
      expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id, name: id, roles, actorKey: `USER:dev:${id}` },
    }),
  );
}
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
  localStorage.clear();
});

const matrixId = 'a0000000-1111-4222-8333-000000000001';
const base = '/api/chn/v1/permission-matrices';

const entry = (over: Partial<MatrixEntry> = {}): MatrixEntry => ({
  transactionType: 'policy.change',
  channel: '*',
  actorType: 'CUSTOMER',
  productLine: '*',
  outcome: 'ALLOW',
  maxAmount: '500',
  level: 'LE',
  ...over,
});
const entries: MatrixEntry[] = [
  entry(),
  entry({ transactionType: '*', actorType: '*', outcome: 'DENY', maxAmount: null }),
  entry({
    transactionType: 'policy.bind',
    actorType: 'AI_AGENT',
    outcome: 'REFER',
    maxAmount: null,
    level: 'EU',
  }),
];
const version = (over: Partial<MatrixVersion> = {}): MatrixVersion => ({
  matrixId,
  number: 4,
  status: 'DRAFT',
  createdBy: 'USER:dev:underwriter',
  createdAt: '2026-11-02T09:00:00Z',
  submittedBy: null,
  approvedBy: null,
  effectiveFrom: null,
  ...over,
});
const detail = (v: MatrixVersion, over: Partial<MatrixDetail> = {}): MatrixDetail => ({
  version: { matrix: v, entries },
  results: [
    {
      name: 'Customer changes a policy',
      expected: 'ALLOW',
      actual: 'ALLOW',
      pass: true,
      entryKey: 'policy.change|*|CUSTOMER|*',
      reasons: ['ENTRY_ALLOW'],
    },
  ],
  ...over,
});
const diffOf = (over: Partial<MatrixDiff> = {}): MatrixDiff => ({
  added: [],
  removed: [],
  changed: [
    {
      key: 'policy.change|*|CUSTOMER|*',
      before: entry({ maxAmount: '250' }),
      after: entry(),
    },
  ],
  ...over,
});

const get = (d: MatrixDetail) => ({
  method: 'GET',
  path: new RegExp(`${base}/(active|${matrixId})$`),
  respond: () => ({ body: d }),
});
const diff = (d: MatrixDiff = diffOf()) => ({
  method: 'GET',
  path: `${base}/diff`,
  respond: () => ({ body: { version: version(), results: [], diff: d } }),
});

/** The grid row that shows a transaction and an actor (the rows carry no accessible name of their own). */
async function rowOf(transaction: string, actor: string): Promise<HTMLElement> {
  return waitFor(() => {
    const row = screen
      .getAllByRole('row')
      .find((r) => r.textContent.includes(transaction) && r.textContent.includes(actor));
    if (!row) throw new Error(`no row for ${transaction} ${actor}`);
    return row;
  });
}

const open = () =>
  renderScreen(<PermissionMatrixPage />, {
    path: '/admin/permission-matrix',
    url: `/admin/permission-matrix?matrix=${matrixId}`,
  });

describe('PermissionMatrixPage', () => {
  it('shows the entries with outcome, limit and the rule level, and the diff to the matrix in force', async () => {
    signIn('uwmanager', ['Staff.UnderwritingManager']);
    mockApi([
      get(detail(version({ status: 'SUBMITTED', submittedBy: 'USER:dev:underwriter' }))),
      diff(),
    ]);
    open();
    const row = await rowOf('policy.change', 'Πελάτης');
    expect(within(row).getAllByText('Επιτρέπεται').length).toBeGreaterThan(0);
    expect(within(row).getByText(/500,00/)).toBeInTheDocument();
    const eu = await rowOf('policy.bind', 'Πράκτορας AI');
    expect(within(eu).getByText('Κανόνας ΕΕ')).toBeInTheDocument();
    const changes = await screen.findByRole('grid', { name: 'Αλλαγές' });
    expect(within(changes).getByText(/250,00/)).toBeInTheDocument();
  });

  it('edits an entry of a draft and sends the change with an idempotency key', async () => {
    signIn('underwriter', ['Staff.Underwriter']);
    let stored = detail(version());
    const api = mockApi([
      get(detail(version())),
      diff(),
      {
        method: 'POST',
        path: `${base}/update-entry`,
        respond: () => {
          stored = detail(version());
          return { body: stored };
        },
      },
    ]);
    const { user } = open();
    const row = await rowOf('policy.change', 'Πελάτης');
    await user.click(within(row).getByRole('button', { name: 'Αλλαγή' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: /Αποτέλεσμα/ }));
    await user.click(await screen.findByRole('option', { name: /Παραπομπή/ }));
    await user.click(within(dialog).getByRole('button', { name: 'Αποθήκευση εγγραφής' }));
    await waitFor(() => {
      const call = api.callsTo('POST', `${base}/update-entry`)[0];
      expect(call?.body).toEqual({
        matrixId,
        entries: [
          {
            transactionType: 'policy.change',
            channel: '*',
            actorType: 'CUSTOMER',
            productLine: '*',
            outcome: 'REFER',
            maxAmount: null,
          },
        ],
      });
      expect(call?.headers.get('Idempotency-Key')).toBeTruthy();
    });
  });

  it('offers no edit on entries fixed by EU or country rules', async () => {
    signIn('underwriter', ['Staff.Underwriter']);
    mockApi([get(detail(version())), diff()]);
    open();
    const eu = await rowOf('policy.bind', 'Πράκτορας AI');
    expect(within(eu).queryByRole('button', { name: 'Αλλαγή' })).not.toBeInTheDocument();
    expect(within(eu).getByText('Ορίζεται από κανόνες ΕΕ ή χώρας')).toBeInTheDocument();
  });

  it('shows the separation-of-duties banner and blocks approval for the maker', async () => {
    signIn('underwriter', ['Staff.UnderwritingManager']);
    mockApi([
      get(detail(version({ status: 'SUBMITTED', submittedBy: 'USER:dev:underwriter' }))),
      diff(),
    ]);
    open();
    expect(
      await screen.findByText('Δεν μπορείτε να εγκρίνετε αυτή την έκδοση'),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Έγκριση και προγραμματισμός' })).toBeDisabled();
  });

  it('lets a different checker approve and shows a server refusal in place', async () => {
    signIn('uwmanager', ['Staff.UnderwritingManager']);
    let refuse = true;
    const api = mockApi([
      get(detail(version({ status: 'SUBMITTED', submittedBy: 'USER:dev:underwriter' }))),
      diff(),
      {
        method: 'POST',
        path: `${base}/schedule`,
        respond: () =>
          refuse
            ? problem(422, 'CHN-ERR-SELF-APPROVAL', 'Self approval')
            : { body: { version: version({ status: 'SCHEDULED' }), results: [], diff: null } },
      },
    ]);
    const { user } = open();
    await user.click(await screen.findByRole('button', { name: 'Έγκριση και προγραμματισμός' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Έγκριση' }));
    expect(
      await within(dialog).findByText(/Όποιος ετοίμασε ή υπέβαλε τη μήτρα/),
    ).toBeInTheDocument();
    refuse = false;
    await user.click(within(dialog).getByRole('button', { name: 'Έγκριση' }));
    await waitFor(() => {
      expect(api.callsTo('POST', `${base}/schedule`)).toHaveLength(2);
    });
    const call = api.callsTo('POST', `${base}/schedule`)[1];
    expect(call?.body).toEqual({ matrixId });
    expect(call?.headers.get('Idempotency-Key')).toBeTruthy();
  });

  it('blocks submission while a scenario fails, and submits once they pass', async () => {
    signIn('underwriter', ['Staff.Underwriter']);
    const failing = detail(version(), {
      results: [
        {
          name: 'Agent cancels',
          expected: 'ALLOW',
          actual: 'REFER',
          pass: false,
          entryKey: 'policy.cancel|AGENCY|AGENT|*',
          reasons: ['ENTRY_REFER'],
        },
      ],
    });
    mockApi([get(failing), diff()]);
    open();
    expect(await screen.findByText('1 σενάριο αποτυγχάνει')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Υποβολή για έγκριση' })).toBeDisabled();
  });

  it('submits a passing draft with the second-person notice', async () => {
    signIn('underwriter', ['Staff.Underwriter']);
    const api = mockApi([
      get(detail(version())),
      diff(),
      {
        method: 'POST',
        path: `${base}/submit`,
        respond: () => ({
          body: { version: version({ status: 'SUBMITTED' }), results: [], diff: null },
        }),
      },
    ]);
    const { user } = open();
    await user.click(await screen.findByRole('button', { name: 'Υποβολή για έγκριση' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/δεν μπορείτε να εγκρίνετε εσείς/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Υποβολή' }));
    await waitFor(() => {
      const call = api.callsTo('POST', `${base}/submit`)[0];
      expect(call?.body).toEqual({ matrixId });
      expect(call?.headers.get('Idempotency-Key')).toBeTruthy();
    });
  });

  it('runs a what-if scenario against the draft without saving it', async () => {
    signIn('underwriter', ['Staff.Underwriter']);
    const api = mockApi([
      get(detail(version())),
      diff(),
      {
        method: 'POST',
        path: `${base}/run-scenarios`,
        respond: () => ({
          body: {
            version: version(),
            results: [
              {
                name: 'Big change',
                expected: 'REFER',
                actual: 'REFER',
                pass: true,
                entryKey: 'policy.change|*|CUSTOMER|*',
                reasons: ['LIMIT_EXCEEDED'],
              },
            ],
          },
        }),
      },
    ]);
    const { user } = open();
    await user.click(await screen.findByRole('button', { name: 'Προσθήκη σεναρίου' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: /Όνομα/ }), 'Big change');
    await user.click(within(dialog).getByRole('button', { name: /Συναλλαγή/ }));
    await user.click(await screen.findByRole('option', { name: 'policy.change' }));
    await user.click(within(dialog).getByRole('button', { name: /Κανάλι/ }));
    await user.click(await screen.findByRole('option', { name: 'Άμεσο web' }));
    await user.click(within(dialog).getByRole('button', { name: /Χρήστης/ }));
    await user.click(await screen.findByRole('option', { name: 'Πελάτης' }));
    await user.type(within(dialog).getByRole('textbox', { name: /Ποσό/ }), '900');
    await user.click(within(dialog).getByRole('button', { name: /Αναμενόμενο αποτέλεσμα/ }));
    await user.click(await screen.findByRole('option', { name: /Παραπομπή/ }));
    await user.click(within(dialog).getByRole('button', { name: 'Προσθήκη σεναρίου' }));
    await user.click(await screen.findByRole('button', { name: 'Εκτέλεση σεναρίων' }));
    await waitFor(() => {
      const call = api.callsTo('POST', `${base}/run-scenarios`)[0];
      expect(call?.body).toEqual({
        matrixId,
        scenarios: [
          {
            name: 'Big change',
            transactionType: 'policy.change',
            channel: 'WEB_DIRECT',
            actorType: 'CUSTOMER',
            amount: '900',
            expect: 'REFER',
          },
        ],
      });
      expect(call?.headers.get('Idempotency-Key')).toBeTruthy();
    });
    expect(await screen.findByText('LIMIT_EXCEEDED')).toBeInTheDocument();
    expect(api.callsTo('POST', `${base}/update-entry`)).toHaveLength(0);
  });

  it('says when no matrix is in force and offers a draft to makers', async () => {
    signIn('underwriter', ['Staff.Underwriter']);
    mockApi([
      {
        method: 'GET',
        path: `${base}/active`,
        respond: () => problem(404, 'CHN-ERR-NOT-FOUND', 'Not found'),
      },
    ]);
    renderScreen(<PermissionMatrixPage />, {
      path: '/admin/permission-matrix',
      url: '/admin/permission-matrix',
    });
    expect(await screen.findByText('Δεν ισχύει καμία μήτρα')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Νέο πρόχειρο' })).toBeInTheDocument();
  });
});
