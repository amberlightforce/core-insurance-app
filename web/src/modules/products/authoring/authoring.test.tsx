import { screen, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import i18n from '../../../i18n';
import { expectNoA11yViolations } from '../../../test/axe';
import { mockApi, problem, renderScreen, type MockRoute } from '../../../test/mockApi';
import { DraftEditorPage } from './DraftEditorPage';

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

const id = '11111111-2222-4333-8444-555555555555';
const editId = '99999999-2222-4333-8444-555555555555';
const draft = {
  product: { code: 'MOTOR-GR', name: { el: 'Αυτοκίνητο', en: 'Motor' } },
  terms: { allowed: ['P12M'], default: 'P12M' },
  elements: [
    { code: 'policyLine', name: { el: 'Γραμμή', en: 'Policy line' }, minimum: 1, maximum: 1 },
    {
      code: 'vehicle',
      name: { el: 'Όχημα', en: 'Vehicle' },
      parent: 'nowhere',
      minimum: 1,
      maximum: 1,
    },
  ],
  coverages: [],
  chargeTypes: [],
};
const state = (extra: Record<string, unknown> = {}) => ({
  changeSetState: {
    changeSetId: id,
    productCode: 'MOTOR-GR',
    baseVersion: '1.0',
    status: 'OPEN',
    recordVersion: 3,
    editCount: 1,
    draft,
    history: [
      {
        editId,
        seq: 1,
        op: 'replace',
        path: '/elements/1/parent',
        actor: 'USER:dev:a',
        at: '2026-11-29T04:12:16Z',
      },
    ],
    ...extra,
  },
  validation: {
    clean: false,
    findings: [
      {
        path: 'elements[1].parent',
        code: 'PFC-LINT-ELEMENT-PARENT',
        messageKey: 'x',
        message: "Parent 'nowhere' is not another element of the version.",
      },
    ],
  },
});

const base = (extra: MockRoute[] = []): MockRoute[] => [
  { method: 'GET', path: `/api/pfc/v1/change-sets/${id}`, respond: () => ({ body: state() }) },
  {
    method: 'GET',
    path: '/api/pfc/v1/product-versions/export',
    respond: () => ({
      body: {
        product: 'MOTOR-GR',
        version: '1.0',
        artefactHash: 'a'.repeat(64),
        format: 'JSON',
        source: JSON.stringify({
          ...draft,
          elements: [draft.elements[0], { ...draft.elements[1], parent: 'policyLine' }],
        }),
      },
    }),
  },
  ...extra,
];

const render = () =>
  renderScreen(<DraftEditorPage />, {
    path: '/products/:code/drafts/:id',
    url: `/products/MOTOR-GR/drafts/${id}`,
  });

describe('authoring editor', () => {
  it('shows the lint finding in words, marks the node and links to the release workbench', async () => {
    mockApi(base());
    const { container } = render();
    expect(
      await screen.findByText('The parent is not another element of this version'),
    ).toBeInTheDocument();
    expect(screen.getByText('PFC-LINT-ELEMENT-PARENT')).toBeInTheDocument();
    expect(screen.getByLabelText('Has findings')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Submit for release' })).toBeInTheDocument();
    await expectNoA11yViolations(container);
  });

  it('saves a node edit as one patch with the record version and an idempotency key', async () => {
    const api = mockApi(
      base([
        {
          method: 'POST',
          path: '/api/pfc/v1/change-sets/edit',
          respond: () => ({ body: state({ recordVersion: 4 }) }),
        },
      ]),
    );
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: /vehicle/ }));
    const name = await screen.findByRole('textbox', { name: 'Name (English)' });
    await user.clear(name);
    await user.type(name, 'Car');
    await user.click(screen.getByRole('button', { name: 'Save 1 change' }));
    await vi.waitFor(() => {
      expect(api.callsTo('POST', '/api/pfc/v1/change-sets/edit')).toHaveLength(1);
    });
    const [call] = api.callsTo('POST', '/api/pfc/v1/change-sets/edit');
    expect(call?.body).toEqual({
      changeSetId: id,
      recordVersion: 3,
      edits: [{ op: 'replace', path: '/elements/1/name/en', value: 'Car' }],
    });
    expect(call?.headers.get('Idempotency-Key')).toMatch(/^[0-9a-f-]{36}$/);
  });

  it('asks to reload when the draft changed meanwhile (stale record version)', async () => {
    mockApi(
      base([
        {
          method: 'POST',
          path: '/api/pfc/v1/change-sets/edit',
          respond: () =>
            problem(409, 'PFC-ERR-STALE', 'Stale', 'The change set changed meanwhile.'),
        },
      ]),
    );
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: /vehicle/ }));
    const name = await screen.findByRole('textbox', { name: 'Name (English)' });
    await user.type(name, 'x');
    await user.click(screen.getByRole('button', { name: 'Save 1 change' }));
    expect(await screen.findByText('Someone else changed this draft')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reload' })).toBeInTheDocument();
  });

  it('reverts an edit from the history', async () => {
    const api = mockApi(
      base([
        {
          method: 'POST',
          path: '/api/pfc/v1/change-sets/revert',
          respond: () => ({ body: state({ recordVersion: 4, history: [], editCount: 0 }) }),
        },
      ]),
    );
    const { user } = render();
    await user.click(await screen.findByRole('tab', { name: /History/ }));
    const list = await screen.findByRole('list', { name: 'Edit history' });
    expect(within(list).getByText('/elements/1/parent')).toBeInTheDocument();
    await user.click(within(list).getByRole('button', { name: 'Revert' }));
    await vi.waitFor(() => {
      expect(api.callsTo('POST', '/api/pfc/v1/change-sets/revert')).toHaveLength(1);
    });
    expect(api.callsTo('POST', '/api/pfc/v1/change-sets/revert')[0]?.body).toEqual({
      changeSetId: id,
      recordVersion: 3,
      editId,
    });
  });

  it('lists the changes against the base version', async () => {
    mockApi(base());
    const { user } = render();
    await user.click(await screen.findByRole('tab', { name: 'Changes' }));
    expect(await screen.findByText('/elements[vehicle]/parent')).toBeInTheDocument();
    expect(screen.getByText('1 change against version 1.0')).toBeInTheDocument();
  });

  it('lists the conflict paths of a refused rebase', async () => {
    mockApi(
      base([
        {
          method: 'GET',
          path: '/api/pfc/v1/products',
          respond: () => ({
            body: {
              items: [{ code: 'MOTOR-GR', versions: [{ version: '1.1', status: 'LOCKED' }] }],
              nextCursor: null,
            },
          }),
        },
        {
          method: 'POST',
          path: '/api/pfc/v1/change-sets/rebase',
          respond: () => ({
            status: 409,
            body: {
              title: 'Conflict',
              status: 409,
              code: 'PFC-ERR-CONFLICT',
              errors: [
                {
                  field: '/elements/1/parent',
                  code: 'PFC-CONFLICT',
                  message: 'Both sides changed this item.',
                },
              ],
            },
          }),
        },
      ]),
    );
    const { user } = render();
    await user.click(await screen.findByRole('button', { name: 'Rebase' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Rebase' }));
    expect(await screen.findByText(/Both sides changed this item/)).toBeInTheDocument();
  });
});
