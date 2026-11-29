import { screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { expectNoA11yViolations } from '../../test/axe';
import { mockApi, problem, renderScreen } from '../../test/mockApi';
import type { ArtefactItem, ReperformResponse, Worksheet } from './api';
import { ArtefactListPage } from './ArtefactListPage';
import { ArtefactPage } from './ArtefactPage';
import { ImportPage } from './ImportPage';
import { buildMapping, parseColumns } from './importMapping';
import { WorksheetPage } from './WorksheetPage';

vi.setConfig({ testTimeout: 60_000 });

const hash = 'a'.repeat(64);

const artefact = (lifecycle: 'ACTIVE' | 'DRAFT', dataStatus = 'ILLUSTRATIVE_TEST_DATA') =>
  ({
    manifest: {
      artefactHash: hash,
      artefactCode: 'MOTOR-GR-RATING',
      label: '1.0.0',
      productCode: 'MOTOR-GR',
      productVersion: '1.0',
      engineVersion: 'rat-engine/1.0',
      dataStatus,
      stepCount: 6,
      tables: [{ slot: 'BASE_RATE', hash: 'b'.repeat(64) }],
      createdAt: '2026-10-19T23:59:47Z',
    },
    status: {
      lifecycle,
      effectiveFrom: '2026-01-01',
      effectiveTo: null,
      activations: [
        {
          activationId: 'x1',
          productVersion: '1.0',
          status: 'Active',
          effectiveFrom: '2026-01-01',
          effectiveTo: null,
        },
      ],
    },
    compatibilityRecords: [
      { productCode: 'MOTOR-GR', productVersion: '1.0', relation: 'PINNED', compatible: true },
    ],
  }) as unknown as ArtefactItem;

const sheet: Worksheet = {
  header: {
    currency: 'EUR',
    productCode: 'MOTOR-GR',
    productVersion: '1.0',
    dataStatus: 'ILLUSTRATIVE_TEST_DATA',
    notice: 'ILLUSTRATIVE TEST DATA.',
    ratingArtefact: 'MOTOR-GR-RATING 1.0.0',
    ratingArtefactHash: hash,
    ratingBasisDate: '2026-11-01',
    mode: 'FULL',
    tableHashes: { BASE_RATE: 'b'.repeat(64) },
  },
  lines: [
    {
      segmentId: 'seg-1',
      coverageCode: 'MTPL',
      chargeType: 'PREM-MTPL',
      annualPremium: '121.50',
      steps: [
        {
          step: 'BASE_RATE',
          kind: 'BASE',
          rule: 'MTPL-CC-2',
          value: '135.00',
          before: '-',
          after: '135.00',
          applied: true,
          explanation: { en: 'Starting premium', el: 'Αρχικό ασφάλιστρο' },
        },
        {
          step: 'VEHICLE_AGE',
          kind: 'FACTOR',
          before: '135.00',
          after: '135.00',
          applied: false,
        },
      ],
    },
  ],
  taxes: [
    {
      coverageCode: 'MTPL',
      chargeType: 'GR-IPT',
      base: '121.50',
      rate: '0.15',
      amount: '18.23',
      provisional: true,
    },
  ],
  totals: { coveragePremium: '121.50', tax: '18.23', gross: '139.73' },
};

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('Rating artefact list', () => {
  const route = {
    method: 'GET' as const,
    path: '/api/rat/v1/rating-artifacts',
    respond: () => ({ body: { items: [artefact('ACTIVE')], nextCursor: null } }),
  };

  it('lists artefacts with the lifecycle and the ILLUSTRATIVE pill', async () => {
    mockApi([route]);
    renderScreen(<ArtefactListPage />, { path: '/rating', url: '/rating' });
    expect(await screen.findByText('MOTOR-GR-RATING 1.0.0')).toBeInTheDocument();
    expect(screen.getAllByText('ΕΝΔΕΙΚΤΙΚΑ').length).toBeGreaterThan(0);
    expect(screen.getAllByText('Ενεργό').length).toBeGreaterThan(0);
    await expectNoA11yViolations();
  });

  it('shows the API problem when the catalogue is forbidden', async () => {
    mockApi([
      {
        ...route,
        respond: () => problem(403, 'PLT-ERR-FORBIDDEN', 'Forbidden'),
      },
    ]);
    renderScreen(<ArtefactListPage />, { path: '/rating', url: '/rating' });
    expect(await screen.findByRole('alert')).toBeInTheDocument();
  });

  it('refuses a malformed worksheet id', async () => {
    mockApi([route]);
    const { user } = renderScreen(<ArtefactListPage />, { path: '/rating', url: '/rating' });
    await screen.findByText('MOTOR-GR-RATING 1.0.0');
    await user.type(screen.getByLabelText('Αναγνωριστικό φύλλου'), 'nope');
    await user.click(screen.getByRole('button', { name: 'Άνοιγμα φύλλου' }));
    expect(await screen.findByText('Εισάγετε 64 δεκαεξαδικούς χαρακτήρες.')).toBeInTheDocument();
  });
});

describe('Rating artefact detail', () => {
  it('shows tables, the activation timeline and the golden-suite run', async () => {
    mockApi([
      {
        method: 'GET',
        path: `/api/rat/v1/rating-artifacts/${hash}`,
        respond: () => ({ body: artefact('ACTIVE') }),
      },
      {
        method: 'POST',
        path: '/api/rat/v1/golden-suites/run',
        respond: () => ({
          body: {
            outcome: 'PASSED',
            results: [{ suite: 'MTPL', total: 3, passed: 3, failedCases: [] }],
            cases: [],
          },
        }),
      },
    ]);
    const { user } = renderScreen(<ArtefactPage />, {
      path: '/rating/artefacts/:hash',
      url: `/rating/artefacts/${hash}`,
    });
    expect(await screen.findByText('BASE_RATE')).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Χρονολόγιο ενεργοποιήσεων' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Εκτέλεση δοκιμών' }));
    expect(await screen.findByText('Όλες οι χρυσές περιπτώσεις πέρασαν')).toBeInTheDocument();
    await expectNoA11yViolations();
  });
});

describe('Worksheet viewer', () => {
  const routes = [
    {
      method: 'GET' as const,
      path: `/api/rat/v1/worksheets/${hash}`,
      respond: () => ({ body: { worksheet: sheet } }),
    },
    {
      method: 'POST' as const,
      path: '/api/rat/v1/worksheets/reperform',
      respond: () => ({
        body: {
          worksheet: sheet,
          matchResult: {
            match: true,
            storedHash: hash,
            reperformedHash: hash,
            storedIntact: true,
            ratingArtefactHash: hash,
            drift: [],
          },
        } satisfies ReperformResponse,
      }),
    },
  ];

  it('renders the step trace, taxes and totals, and reperforms to an identical hash', async () => {
    mockApi(routes);
    const { user } = renderScreen(<WorksheetPage />, {
      path: '/rating/worksheets/:id',
      url: `/rating/worksheets/${hash}`,
    });
    expect(await screen.findByText('Αρχικό ασφάλιστρο')).toBeInTheDocument();
    expect(screen.getAllByText('BASE_RATE').length).toBeGreaterThan(0);
    expect(screen.getByText('Προσωρινό')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Επανεκτέλεση' }));
    expect(await screen.findByText('Πανομοιότυπο: ίδιο αποτύπωμα')).toBeInTheDocument();
    await expectNoA11yViolations();
  });
});

describe('Rate-table import', () => {
  it('parses column lines and builds the mapping', () => {
    expect(parseColumns('coverageCode:string:coverage\nvalue:decimal')).toEqual([
      { name: 'coverageCode', type: 'string', expression: 'coverage' },
      { name: 'value', type: 'decimal' },
    ]);
    const mapping = buildMapping({
      code: ' T1 ',
      version: '',
      effectiveFrom: '2027-01-01',
      hitPolicy: 'First',
      dataStatus: 'ILLUSTRATIVE_TEST_DATA',
      inputs: 'a:int:x',
      outputs: 'v:decimal',
    });
    expect(mapping).toMatchObject({ code: 'T1', effectiveFrom: '2027-01-01' });
    expect(mapping).not.toHaveProperty('version');
  });

  it('validates and lists every finding before the import is offered', async () => {
    mockApi([
      {
        method: 'POST',
        path: '/api/rat/v1/rate-tables/validate',
        respond: () => ({
          body: {
            tableVersion: { code: 'T1', ruleCount: 2 },
            validationReport: {
              valid: false,
              errors: [{ severity: 'ERROR', code: 'EFFECTIVE-FROM', message: 'Bad date.' }],
              warnings: [
                {
                  severity: 'WARNING',
                  code: 'BAND-GAP',
                  row: 2,
                  column: 'displacement',
                  message: 'Gap between rows.',
                },
              ],
            },
          },
        }),
      },
    ]);
    const { user } = renderScreen(<ImportPage />, {
      path: '/rating/import',
      url: '/rating/import',
    });
    await user.type(screen.getByLabelText('Περιεχόμενο CSV'), 'id,value');
    await user.type(screen.getByLabelText('Κωδικός πίνακα'), 'T1');
    await user.click(screen.getByRole('button', { name: 'Έλεγχος' }));
    expect(await screen.findByText('Bad date.')).toBeInTheDocument();
    expect(screen.getByText('Gap between rows.')).toBeInTheDocument();
    expect(screen.getByText('Μη έγκυρο')).toBeInTheDocument();
    await expectNoA11yViolations();
  });
});
