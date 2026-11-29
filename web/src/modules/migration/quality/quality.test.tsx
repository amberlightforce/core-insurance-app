import { screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { DevSession } from '../../../dev-auth/devAuth';
import { expectNoA11yViolations } from '../../../test/axe';
import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import type { DqFindingList, MappingPreview, MappingSpec, StagingSnapshot } from './api';
import { MappingPage } from './MappingPage';
import { QualityPage } from './QualityPage';

vi.setConfig({ testTimeout: 60_000 });

const snapId = '33333333-3333-4333-8333-333333333333';
const runId = '44444444-4444-4444-8444-444444444444';
const findingId = '55555555-5555-4555-8555-555555555555';
const specId = '66666666-6666-4666-8666-666666666666';

function signIn(roles: string[]) {
  const session: DevSession = {
    accessToken: 'test',
    expiresAt: '2099-01-01T00:00:00Z',
    user: { id: 'u', name: 'u', roles, actorKey: 'USER:dev:u' },
  };
  sessionStorage.setItem('coreins.devSession', JSON.stringify(session));
}

const snapshot: StagingSnapshot = {
  snapshotId: snapId,
  source: 'GR1',
  snapshot: 'EXTRACT-1',
  version: 1,
  status: 'ACTIVE',
  format: 'JSON',
  contentHash: 'abc',
  recordCount: 22,
  counts: { Person: 10, Policy: 12 },
  loadedBy: 'USER:dev:u',
  loadedAt: '2026-11-29T06:00:00Z',
};

const findings: DqFindingList = {
  run: {
    runId,
    snapshotId: snapId,
    source: 'GR1',
    snapshot: 'EXTRACT-1',
    ruleSetVersion: 1,
    recordCount: 22,
    errorCount: 1,
    warningCount: 0,
    findingsByRule: { 'FMT.AFM': 1 },
    profile: [
      {
        objectType: 'Person',
        recordCount: 10,
        fields: [
          {
            field: 'afm',
            present: 10,
            nullCount: 0,
            blankCount: 0,
            nullRate: '0.0000',
            distinct: 10,
          },
        ],
      },
    ],
    runBy: 'USER:dev:u',
    runAt: '2026-11-29T06:00:00Z',
  },
  total: 1,
  items: [
    {
      findingId,
      runId,
      snapshotId: snapId,
      recordId: runId,
      objectType: 'Person',
      legacyKey: 'P-103',
      ruleCode: 'FMT.AFM',
      severity: 'ERROR',
      field: 'afm',
      message: 'Άκυρο ΑΦΜ',
      status: 'OPEN',
    },
  ],
};

const spec: MappingSpec = {
  specId,
  name: 'GR1.Policy.POL',
  version: 1,
  status: 'PENDING_APPROVAL',
  sourceObjectType: 'Policy',
  targetModule: 'POL',
  targetObjectType: 'Policy',
  fields: [{ target: 'coverCode', source: 'coverCode', transform: 'ENUM', codeMap: 'COVER' }],
  codeMaps: [{ name: 'COVER', entries: [{ legacy: 'MTPL', core: 'MTPL_BASIC' }] }],
  contentHash: 'deadbeefdeadbeefdeadbeefdeadbeef',
  createdBy: 'USER:dev:mig',
  createdAt: '2026-11-29T06:00:00Z',
  requestedBy: 'USER:dev:mig',
};

const snapshotRoute = {
  method: 'GET' as const,
  path: '/api/mig/v1/staging/snapshots',
  respond: () => ({ body: { items: [snapshot] } }),
};

const routes = [
  snapshotRoute,
  {
    method: 'GET' as const,
    path: '/api/mig/v1/quality/findings',
    respond: () => ({ body: findings }),
  },
];

beforeEach(() => {
  signIn(['Platform.Admin']);
});
afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
  localStorage.clear();
});

describe('migration data quality', () => {
  it('lists findings and lets a data steward waive one with a reason and expiry', async () => {
    const api = mockApi([
      ...routes,
      {
        method: 'POST',
        path: '/api/mig/v1/quality/waive',
        respond: () => ({ body: { waiverId: runId, findingId } }),
      },
    ]);
    const { container, user } = renderScreen(<QualityPage />, {
      path: '/admin/migration/quality',
      url: '/admin/migration/quality',
    });
    expect(await screen.findByText('P-103')).toBeInTheDocument();
    expect(screen.getByText('Άκυρο ΑΦΜ')).toBeInTheDocument();
    await expectNoA11yViolations(container);

    await user.click(screen.getByRole('button', { name: 'Παραίτηση από FMT.AFM για P-103' }));
    await user.click(await screen.findByRole('button', { name: 'Παραίτηση από εύρημα' }));
    expect(await screen.findByText('Συμπληρώστε αιτιολογία.')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Αιτιολογία'), 'Εκκρεμεί διόρθωση από την πηγή');
    await user.click(screen.getByRole('button', { name: 'Παραίτηση από εύρημα' }));
    await waitFor(() => {
      expect(api.callsTo('POST', '/api/mig/v1/quality/waive')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/mig/v1/quality/waive')[0]?.body).toMatchObject({
      findingId,
      reason: 'Εκκρεμεί διόρθωση από την πηγή',
    });
  });

  it('tells the migration manager that waiving is for stewards and shows no waive button', async () => {
    signIn(['Staff.MigrationManager']);
    mockApi(routes);
    renderScreen(<QualityPage />, {
      path: '/admin/migration/quality',
      url: '/admin/migration/quality',
    });
    expect(
      await screen.findByText('Την παραίτηση κάνει ο διαχειριστής δεδομένων'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Παραίτηση από/ })).toBeNull();
  });

  it('asks for a profile run when the snapshot has none', async () => {
    mockApi([
      snapshotRoute,
      {
        method: 'GET',
        path: '/api/mig/v1/quality/findings',
        respond: () => problem(404, 'MIG-ERR-NOT-FOUND', 'Not found'),
      },
    ]);
    renderScreen(<QualityPage />, {
      path: '/admin/migration/quality',
      url: '/admin/migration/quality',
    });
    expect(await screen.findByText(/δεν έχει αναλυθεί/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Εκτέλεση προφίλ και κανόνων' })).toBeInTheDocument();
  });
});

describe('migration mapping', () => {
  const mappingRoutes = [
    snapshotRoute,
    {
      method: 'GET' as const,
      path: '/api/mig/v1/mapping/specs',
      respond: () => ({ body: { items: [spec] } }),
    },
  ];

  it('shows the spec, its code table and runs a preview with unmapped codes', async () => {
    const preview: MappingPreview = {
      specId,
      specVersion: 1,
      specStatus: 'PENDING_APPROVAL',
      snapshotId: snapId,
      sampled: 2,
      clean: 1,
      withIssues: 1,
      items: [
        {
          legacyKey: 'POL-1',
          objectType: 'Policy',
          legacyId: 'POL-1',
          itemHash: 'h1',
          payload: { coverCode: 'MTPL_BASIC' },
          issues: [],
        },
        {
          legacyKey: 'POL-2',
          objectType: 'Policy',
          legacyId: 'POL-2',
          itemHash: 'h2',
          payload: {},
          issues: [{ code: 'UNMAPPED_CODE', field: 'coverCode', message: 'x' }],
        },
      ],
      unmappedCodes: [{ codeMap: 'COVER', value: 'FIRE', count: 1 }],
    };
    const api = mockApi([
      ...mappingRoutes,
      { method: 'POST', path: '/api/mig/v1/mapping/preview', respond: () => ({ body: preview }) },
    ]);
    const { container, user } = renderScreen(<MappingPage />, {
      path: '/admin/migration/mapping',
      url: '/admin/migration/mapping',
    });
    expect(await screen.findByText('Αναμονή για δεύτερο πρόσωπο')).toBeInTheDocument();
    expect(screen.getByText('MTPL_BASIC')).toBeInTheDocument();
    await expectNoA11yViolations(container);
    await user.click(screen.getByRole('button', { name: 'Εκτέλεση προεπισκόπησης' }));
    expect(await screen.findByText('COVER: FIRE (1 εγγραφές)')).toBeInTheDocument();
    expect(api.callsTo('POST', '/api/mig/v1/mapping/preview')[0]?.body).toMatchObject({
      specId,
      snapshotId: snapId,
      sampleSize: 25,
    });
  });

  it('shows the separation-of-duties refusal when the maker approves', async () => {
    mockApi([
      ...mappingRoutes,
      {
        method: 'POST',
        path: '/api/mig/v1/mapping/publish',
        respond: () =>
          problem(403, 'MIG-ERR-SOD', 'Forbidden', 'The maker cannot approve their own spec.'),
      },
    ]);
    const { user } = renderScreen(<MappingPage />, {
      path: '/admin/migration/mapping',
      url: '/admin/migration/mapping',
    });
    await user.click(await screen.findByRole('button', { name: 'Έγκριση' }));
    await user.click(await screen.findByRole('button', { name: 'Έγκριση', description: '' }));
    expect(await screen.findByText('MIG-ERR-SOD')).toBeInTheDocument();
  });
});
