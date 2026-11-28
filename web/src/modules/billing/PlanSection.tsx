import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import {
  Banner,
  Button,
  Select,
  TextField,
  announce,
  dateColumn,
  moneyColumn,
  textColumn,
  type DataColumn,
} from '../../design-system';
import {
  paymentMethods,
  useChangePlan,
  usePlanCatalogue,
  usePlanPreview,
  useTermPlans,
  type BillingPreviewComputeResponse,
  type TermPlan,
} from './ops/mandateApi';
import { LinkButton } from '../staff/LinkButton';
import { ProblemBanner } from '../staff/ProblemBanner';
import { QueryView } from '../staff/QueryView';
import { SimpleTable } from '../staff/SimpleTable';
import styles from '../staff/staff.module.css';

type Line = BillingPreviewComputeResponse['fullSchedule'][number];

/** Plan selector and schedule preview of one policy term (bil.PaymentPlan.list/change, bil.BillingPreview.compute). */
function TermPlanPanel({ term }: { term: TermPlan }) {
  const { t } = useTranslation('billing');
  const key = useIdempotencyKey();
  const catalogue = usePlanCatalogue(term.productCode);
  const [planCode, setPlanCode] = useState<string | null>(null);
  const [method, setMethod] = useState<string | null>(null);
  const [dueDay, setDueDay] = useState('');
  const chosenPlan = planCode ?? term.planCode;
  const chosenMethod = method ?? term.method;
  const day = dueDay.trim() === '' ? undefined : Number(dueDay);
  const dayInvalid = day !== undefined && (!Number.isInteger(day) || day < 1 || day > 31);

  const preview = usePlanPreview();
  const change = useChangePlan((response) => {
    key.release();
    announce(t('plan.changed', { plan: response.planCode ?? chosenPlan }));
  });
  const cancelled = !!term.cancelledEffective;

  const columns: DataColumn<Line>[] = [
    textColumn<Line>('no', t('plan.columns.no'), (r) => String(r.instalmentNo)),
    dateColumn<Line>('due', t('plan.columns.due'), (r) => r.dueDate),
    moneyColumn<Line>('amount', t('plan.columns.amount'), (r) => r.amount.amount, {
      currency: preview.data?.total.currency ?? 'EUR',
    }),
  ];

  const request = {
    termId: term.termId,
    planCode: chosenPlan,
    method: chosenMethod,
    ...(day !== undefined && !dayInvalid ? { dueDay: day } : {}),
  };

  return (
    <div
      className={styles.stack}
      aria-label={t('plan.termLabel', { policy: term.policyNumber, term: term.termNumber })}
      role="group"
    >
      <p className={styles.muted}>
        {t('plan.current', {
          policy: term.policyNumber,
          term: term.termNumber,
          plan: term.planCode,
          method: t(`plan.methods.${term.method}`, { defaultValue: term.method }),
        })}
      </p>
      <QueryView query={catalogue}>
        {(plans) => (
          <div className={styles.grid}>
            <Select
              label={t('plan.plan')}
              isDisabled={cancelled}
              options={plans.plans.map((p) => ({
                id: p.planCode,
                label: t('plan.option', { plan: p.planCode, n: p.instalments }),
              }))}
              value={chosenPlan}
              onChange={setPlanCode}
            />
            <Select
              label={t('plan.method')}
              isDisabled={cancelled}
              options={paymentMethods.map((m) => ({ id: m, label: t(`plan.methods.${m}`) }))}
              value={chosenMethod}
              onChange={setMethod}
            />
            <TextField
              label={t('plan.dueDay')}
              inputMode="numeric"
              isDisabled={cancelled}
              value={dueDay}
              onChange={setDueDay}
              {...(dayInvalid ? { errorMessage: t('plan.dueDayInvalid') } : {})}
            />
          </div>
        )}
      </QueryView>
      {chosenMethod === 'DIRECT_DEBIT' ? (
        <Banner variant="info" live="none" title={t('plan.mandateNeeded')}>
          <LinkButton variant="ghost" to={`/billing/mandates`}>
            {t('plan.openMandates')}
          </LinkButton>
        </Banner>
      ) : null}
      <div className={styles.actions}>
        <Button
          variant="secondary"
          isDisabled={cancelled || dayInvalid}
          isLoading={preview.isPending}
          onPress={() => {
            preview.mutate({
              termId: term.termId,
              planCode: chosenPlan,
              ...(day !== undefined && !dayInvalid ? { dueDay: day } : {}),
            });
          }}
        >
          {t('plan.preview')}
        </Button>
        <Button
          variant="primary"
          isDisabled={cancelled || dayInvalid}
          isLoading={change.isPending}
          onPress={() => {
            change.mutate({ request, key: key.keyFor(request) });
          }}
        >
          {t('plan.apply')}
        </Button>
      </div>
      {preview.isError ? (
        <ProblemBanner error={preview.error} title={t('plan.previewFailed')} />
      ) : null}
      {change.isError ? <ProblemBanner error={change.error} title={t('plan.failed')} /> : null}
      {change.isSuccess ? (
        <Banner
          variant="success"
          live="status"
          title={t('plan.changed', { plan: change.data.planCode ?? chosenPlan })}
        />
      ) : null}
      {preview.data ? (
        <SimpleTable<Line>
          aria-label={t('plan.scheduleTitle')}
          columns={columns}
          data={preview.data.fullSchedule}
          getRowId={(r) => String(r.instalmentNo)}
          footerTotal={{
            label: t('plan.total'),
            value: preview.data.total.amount,
            currency: preview.data.total.currency,
          }}
        />
      ) : null}
    </div>
  );
}

/** Plan section of the billing account: one panel per policy term. */
export function PlanSection({ accountId }: { accountId: string }) {
  const { t } = useTranslation('billing');
  const query = useTermPlans(accountId);
  return (
    <QueryView query={query}>
      {(page) =>
        page.items.length === 0 ? (
          <p className={styles.muted}>{t('account.noTerms')}</p>
        ) : (
          <div className={styles.stack}>
            {page.items.map((term) => (
              <TermPlanPanel key={term.planInstanceId} term={term} />
            ))}
          </div>
        )
      }
    </QueryView>
  );
}
