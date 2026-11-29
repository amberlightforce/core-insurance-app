import { expect, test } from '@playwright/test';
import { call, cents, signIn, type Json } from './support/api.js';

// E2E-13 finance operations (BO-FIN-17): the manual journal four-eyes flow, the trial balance and the period close, against the
// real API. A maker proposes a manual journal and submits it; the maker cannot decide it (maker is not checker); another user
// approves it; it is POSTED and shows in the trial balance; the earning run is done, the close checklist is signed off, the
// period is soft closed and locked by a second person than the one who soft closed it; a locked period refuses new journals.
// Runs through tests/e2e/run-e2e13.sh on its own stack. Personas: finance (maker), finance2 (checker).

const PERIOD = '2026-06';
const DATE = '2026-06-15';
const AS_OF = '2026-06-30';

const journal = {
  description: 'E2E-13 accrual correction',
  book: 'IFRS17',
  accountingDate: DATE,
  currency: 'EUR',
  evidence: { reference: 'E2E13-DOC-1' },
  lines: [
    { account: 'GL-1110', side: 'DEBIT', amount: '120.00' },
    { account: 'GL-1210', side: 'CREDIT', amount: '120.00' },
  ],
};

test('E2E-13 finance operations: manual journal, trial balance, period close', async ({ request }) => {
  test.setTimeout(300_000);
  const maker = await signIn(request, 'finance');
  const checker = await signIn(request, 'finance2');

  const trialBalance = async (): Promise<bigint> => {
    const tb = await call(request, maker, 'GET', `/api/fin/v1/balances/trial-balance?period=${PERIOD}&book=IFRS17`);
    expect(tb.status, tb.text).toBe(200);
    const row = (tb.body['balances'] as Json[]).find((r) => r['account'] === 'GL-1110');
    return row ? cents(row['debit'] as string) : 0n;
  };
  const debitBefore = await trialBalance();

  // ---- 1. The maker stores a DRAFT; nothing is posted yet.
  const created = await call(request, maker, 'POST', '/api/fin/v1/manual-journals', journal);
  expect(created.status, created.text).toBe(201);
  const mj = created.body['manualJournal'] as Json;
  expect(mj['status']).toBe('DRAFT');
  const id = mj['id'] as string;
  expect(await trialBalance(), 'a draft posts nothing').toBe(debitBefore);

  // ---- 2. Submit; the maker cannot decide their own journal.
  const submitted = await call(request, maker, 'POST', '/api/fin/v1/manual-journals/submit', { id });
  expect(submitted.status, submitted.text).toBe(200);
  expect((submitted.body['manualJournal'] as Json)['status']).toBe('SUBMITTED');
  const own = await call(request, maker, 'POST', '/api/fin/v1/manual-journals/decide', { id, decision: 'APPROVE' });
  expect(own.status, own.text).toBeGreaterThanOrEqual(400);
  expect(own.body['code']).toBe('FIN-ERR-SOD');
  expect(await trialBalance(), 'a refused decision posts nothing').toBe(debitBefore);

  // ---- 3. The checker approves; the journal is POSTED and shows in the trial balance.
  const approved = await call(request, checker, 'POST', '/api/fin/v1/manual-journals/decide', { id, decision: 'APPROVE', comment: 'Evidence checked' });
  expect(approved.status, approved.text).toBe(200);
  expect((approved.body['manualJournal'] as Json)['status']).toBe('POSTED');
  expect((approved.body['postedIds'] as string[]).length).toBeGreaterThan(0);
  expect(await trialBalance()).toBe(debitBefore + 12000n);
  const again = await call(request, checker, 'GET', `/api/fin/v1/manual-journals/${id}`);
  expect((again.body['manualJournal'] as Json)['status']).toBe('POSTED');

  // ---- 4. Earning run, then the close checklist.
  const earning = await call(request, maker, 'POST', '/api/fin/v1/earning/run', { asOf: AS_OF });
  expect(earning.status, earning.text).toBe(200);
  const status = await call(request, maker, 'GET', '/api/fin/v1/earning/status');
  expect((status.body['run'] as Json)['period']).toBe(PERIOD);

  for (const task of ['INTAKE_EXCEPTIONS', 'RECONCILIATIONS', 'EARNING_RUN', 'MANUAL_JOURNALS']) {
    const signed = await call(request, maker, 'POST', '/api/fin/v1/close/sign-off', { period: PERIOD, task });
    expect(signed.status, `${task}: ${signed.text}`).toBe(200);
  }
  const tasks = await call(request, maker, 'GET', `/api/fin/v1/close/tasks?period=${PERIOD}`);
  expect((tasks.body['tasks'] as Json[]).every((t) => t['status'] === 'SIGNED_OFF')).toBe(true);

  // ---- 5. Soft close; the same person cannot lock; a second person does.
  const soft = await call(request, maker, 'POST', '/api/fin/v1/close/soft-close', { period: PERIOD, reason: 'Checklist complete' });
  expect(soft.status, soft.text).toBe(200);
  expect(soft.body['state']).toBe('SOFT_CLOSED');
  const selfLock = await call(request, maker, 'POST', '/api/fin/v1/close/lock', { period: PERIOD, reason: 'Lock' });
  expect(selfLock.status, selfLock.text).toBe(422);
  expect(selfLock.body['code']).toBe('FIN-ERR-APPROVAL-REQUIRED');
  const locked = await call(request, checker, 'POST', '/api/fin/v1/close/lock', { period: PERIOD, reason: 'All clear' });
  expect(locked.status, locked.text).toBe(200);
  expect(locked.body['state']).toBe('LOCKED');
  expect(locked.body['closedForPosting']).toBe(true);

  const periods = await call(request, maker, 'GET', '/api/fin/v1/periods');
  expect((periods.body['items'] as Json[]).find((p) => p['period'] === PERIOD)?.['state']).toBe('LOCKED');

  // ---- 6. A locked period refuses a new journal.
  const refused = await call(request, maker, 'POST', '/api/fin/v1/manual-journals', { ...journal, evidence: { reference: 'E2E13-DOC-2' } });
  expect(refused.status, refused.text).toBe(422);
  expect(refused.body['code']).toBe('FIN-ERR-PERIOD-LOCKED');
});
