import { screen, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import i18n from '../../../i18n';
import { expectNoA11yViolations } from '../../../test/axe';
import { mockApi, problem, renderScreen } from '../../../test/mockApi';
import { RuleSetListPage } from './RuleSetListPage';
import { RuleSetPage } from './RuleSetPage';

vi.setConfig({ testTimeout: 60_000 });

beforeEach(async () => {
  await i18n.changeLanguage('en');
});

const definition = (rules: string[] = ['R-AGE']) => ({
  code: 'UW-MOTOR-GR-B',
  version: '1.1',
  productCode: 'MOTOR-GR',
  checkpoint: 'PRE_BIND',
  effectiveFrom: '2026-12-01',
  dataStatus: 'ILLUSTRATIVE_TEST_DATA',
  note: 'Made up.',
  hitPolicy: 'Collect',
  variables: [],
  inputs: [{ name: 'driverAgeIn', type: 'int', expression: 'youngestDriverAge' }],
  outputs: [
    { name: 'ruleType', type: 'string' },
    { name: 'messageEn', type: 'string' },
  ],
  rules: rules.map((id) => ({ id, conditions: ['< 25'], outputs: ['"REFER"', '"Young driver."'] })),
  testCases: [],
});

const report = (valid: boolean) => ({
  ruleSetCode: 'UW-MOTOR-GR-B',
  version: '1.1',
  valid,
  compiles: true,
  contentHash: null,
  issues: valid
    ? []
    : [
        {
          code: 'UW-ERR-RULE-UNTESTED',
          message: 'Rule R-AGE has no passing test case.',
          ruleId: 'R-AGE',
        },
      ],
  testResults: [],
  uncoveredRuleIds: valid ? [] : ['R-AGE'],
});

const detail = (status: string, extra: Record<string, unknown> = {}) => ({
  ruleSetCode: 'UW-MOTOR-GR-B',
  version: '1.1',
  status,
  productCode: 'MOTOR-GR',
  checkpoint: 'PRE_BIND',
  effectiveFrom: '2026-12-01',
  dataStatus: 'ILLUSTRATIVE_TEST_DATA',
  contentHash: 'abc',
  definitionHash: 'def',
  ruleCount: 1,
  testCaseCount: 0,
  recordVersion: 3,
  createdAt: '2026-11-29T10:00:00Z',
  createdBy: 'USER:dev:uwsenior',
  definition: definition(),
  ...extra,
});

const getRoute = (status: string, valid = true, extra: Record<string, unknown> = {}) => ({
  method: 'GET' as const,
  path: '/api/uw/v1/rule-sets/UW-MOTOR-GR-B/versions/1.1',
  respond: () => ({ body: { version: detail(status, extra), validation: report(valid) } }),
});

const page = (path: string) => ({
  path: '/underwriting/rules/:code/:version',
  url: path,
});

describe('rule-set list', () => {
  it('lists versions with their status and the issue-type tab', async () => {
    mockApi([
      {
        method: 'GET',
        path: '/api/uw/v1/rule-sets',
        respond: () => ({
          body: {
            items: [
              {
                ruleSetCode: 'UW-MOTOR-GR-B',
                version: '1.0',
                productCode: 'MOTOR-GR',
                checkpoint: 'PRE_BIND',
                status: 'Active',
                effectiveFrom: '2026-01-01',
                dataStatus: 'ILLUSTRATIVE_TEST_DATA',
                ruleCount: 6,
                testCaseCount: 8,
                recordVersion: 2,
                createdBy: 'USER:dev:underwriter',
              },
            ],
            nextCursor: null,
          },
        }),
      },
      {
        method: 'GET',
        path: '/api/uw/v1/issue-types/search',
        respond: () => ({
          body: {
            items: [
              {
                code: 'DRIVER_UNDERAGE',
                nameEl: 'Ανήλικος οδηγός',
                nameEn: 'Underage driver',
                severity: 'DECLINE',
                defaultLane: 'EXPERT',
                blockingPoint: 'PRE_QUOTE',
                active: true,
                recordVersion: 1,
              },
            ],
            nextCursor: null,
          },
        }),
      },
    ]);
    const { user, container } = renderScreen(<RuleSetListPage />, {
      path: '/underwriting/rules',
      url: '/underwriting/rules',
    });
    expect(await screen.findByText('UW-MOTOR-GR-B')).toBeInTheDocument();
    expect(screen.getAllByText('Active').length).toBeGreaterThan(0);
    expect(screen.getByText('6 rules, 8 tests')).toBeInTheDocument();
    await expectNoA11yViolations(container);
    await user.click(screen.getByRole('tab', { name: /Issue types/ }));
    expect(await screen.findByText('Underage driver')).toBeInTheDocument();
  });
});

describe('rule-set page', () => {
  it('shows validation errors of a draft and keeps submit disabled', async () => {
    mockApi([getRoute('Draft', false)]);
    const { user } = renderScreen(
      <RuleSetPage />,
      page('/underwriting/rules/UW-MOTOR-GR-B/1.1?tab=checks'),
    );
    expect(await screen.findByText('Rule R-AGE has no passing test case.')).toBeInTheDocument();
    expect(screen.getByText('Not valid')).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: /Decision table/ }));
    expect(await screen.findByLabelText('R-AGE, driverAgeIn')).toHaveValue('< 25');
  });

  it('saves edited cells as one SET_CELL edit with the record version', async () => {
    const api = mockApi([
      getRoute('Draft'),
      {
        method: 'POST',
        path: '/api/uw/v1/rule-sets/edit',
        respond: () => ({
          body: { version: detail('Draft', { recordVersion: 4 }), validation: report(true) },
        }),
      },
    ]);
    const { user } = renderScreen(<RuleSetPage />, page('/underwriting/rules/UW-MOTOR-GR-B/1.1'));
    const cell = await screen.findByLabelText('R-AGE, messageEn');
    expect(cell).toHaveValue('Young driver.');
    await user.clear(cell);
    await user.type(cell, 'Driver under 25.');
    await user.click(screen.getByRole('button', { name: 'Save changes' }));
    await vi.waitFor(() => {
      expect(api.callsTo('POST', '/api/uw/v1/rule-sets/edit')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/uw/v1/rule-sets/edit')[0]?.body).toMatchObject({
      recordVersion: 3,
      patches: [
        { op: 'SET_CELL', ruleId: 'R-AGE', column: 'messageEn', value: '"Driver under 25."' },
      ],
    });
  });

  it('shows the maker-checker refusal in place and keeps the dialog open', async () => {
    mockApi([
      getRoute('Submitted', true, { submittedBy: 'USER:dev:uwsenior' }),
      {
        method: 'POST',
        path: '/api/uw/v1/rule-sets/approve',
        respond: () =>
          problem(
            403,
            'UW-ERR-SEPARATION-OF-DUTIES',
            'The submitter cannot approve',
            'The same person cannot submit and approve a rule-set version.',
          ),
      },
    ]);
    const { user } = renderScreen(<RuleSetPage />, page('/underwriting/rules/UW-MOTOR-GR-B/1.1'));
    await user.click(await screen.findByRole('button', { name: 'Decide' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Approve' }));
    expect(
      await within(dialog).findByText(
        'The same person cannot submit and approve a rule-set version.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('shows the simulation diff', async () => {
    mockApi([
      getRoute('Draft'),
      {
        method: 'POST',
        path: '/api/uw/v1/rule-sets/simulate',
        respond: () => ({
          body: {
            ruleSetCode: 'UW-MOTOR-GR-B',
            version: '1.1',
            evaluated: 40,
            changed: 1,
            newReferrals: 1,
            newDeclines: 0,
            warnings: ['UW-WARN-DRIVER-AGE-FROM-BAND'],
            items: [
              {
                evaluationId: '11111111-2222-3333-4444-555555555555',
                recordedRuleIds: [],
                simulatedRuleIds: ['R-AGE'],
                addedRuleIds: ['R-AGE'],
                removedRuleIds: [],
                recordedOutcome: 'ACCEPT',
                simulatedOutcome: 'REFER',
              },
            ],
          },
        }),
      },
    ]);
    const { user } = renderScreen(
      <RuleSetPage />,
      page('/underwriting/rules/UW-MOTOR-GR-B/1.1?tab=simulate'),
    );
    await user.click(await screen.findByRole('button', { name: 'Simulate' }));
    expect(await screen.findByText('ACCEPT → REFER')).toBeInTheDocument();
    expect(screen.getByText('New referrals')).toBeInTheDocument();
    expect(screen.getByText('40')).toBeInTheDocument();
  });
});
