import { parseDate } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import type { PolicyGetResponse } from '../../../api/types';
import { DatePicker, TextField } from '../../../design-system';
import { addDays, athensToday } from '../../quote/time';
import { QueryView } from '../../staff/QueryView';
import styles from '../../staff/staff.module.css';
import { reactivate, suspend } from '../lifecycle/api';
import { CheckAndConfirm, LifecycleHeader, NotAvailable } from '../lifecycle/LifecycleShell';
import { isSuspended } from '../lifecycle/model';
import { changeInstant, lastDayOfTerm } from './logic';
import { useServicingPolicy } from './useServicingPolicy';

/** Suspension and reactivation of a term's cover: one page, the action follows the term's suspension flag. */
export function SuspensionPage() {
  const { policyId = '' } = useParams();
  const policy = useServicingPolicy(policyId);
  return (
    <div className={styles.page}>
      <QueryView query={policy}>
        {(data) => <SuspensionForm key={policyId} data={data} />}
      </QueryView>
    </div>
  );
}

function SuspensionForm({ data }: { data: PolicyGetResponse }) {
  const { t } = useTranslation('policy');
  const { policy, term } = data;
  const [date, setDate] = useState(athensToday());
  const [reason, setReason] = useState('');
  const [evidence, setEvidence] = useState('');
  const [touched, setTouched] = useState(false);

  const suspended = isSuspended(data.transactions);
  const mode = suspended ? 'reactivate' : 'suspend';
  const live = term?.state === 'IN_FORCE' || term?.state === 'SCHEDULED';
  const reasonMissing = reason.trim() === '';

  const header = (
    <LifecycleHeader
      data={data}
      overline={t('lifecycle.suspension.overline')}
      title={t(`lifecycle.${mode}.title`)}
    />
  );
  if (!term || !live) {
    return (
      <>
        {header}
        <NotAvailable
          policyId={policy.policyId}
          title={t('lifecycle.suspension.unavailable.title')}
          body={t('lifecycle.suspension.unavailable.body')}
        />
      </>
    );
  }

  const today = athensToday();
  const from = term.period.from ? changeInstantDate(term.period.from) : today;
  const min = from > today ? from : today;
  const last = term.period.to ? lastDayOfTerm(term.period.to) : addDays(today, 365);

  const build = () => {
    setTouched(true);
    if (reasonMissing || !date) return null;
    return {
      termId: term.termId,
      effectiveAt: changeInstant(date),
      reason: reason.trim(),
      ...(evidence.trim() ? { evidence: evidence.trim() } : {}),
    };
  };

  return (
    <>
      {header}
      <CheckAndConfirm
        policyId={policy.policyId}
        build={build}
        formKey={`${mode}|${date}|${reason}|${evidence}`}
        run={(request, key, dryRun) => (suspended ? reactivate : suspend)(request, key, dryRun)}
        texts={{
          check: t('lifecycle.check'),
          checked: t(`lifecycle.${mode}.checked`),
          checkedBody: t(`lifecycle.${mode}.checkedBody`),
          commit: t(`lifecycle.${mode}.commit`),
          dialogTitle: t(`lifecycle.${mode}.dialog.title`),
          dialogBody: t(`lifecycle.${mode}.dialog.body`),
          dialogCheck: t(`lifecycle.${mode}.dialog.check`),
          done: t(`lifecycle.${mode}.done`),
          doneBody: t(`lifecycle.${mode}.doneBody`),
          failed: t(`lifecycle.${mode}.failed`),
        }}
      >
        <p className={styles.muted}>{t(`lifecycle.${mode}.help`)}</p>
        <DatePicker
          label={t('lifecycle.effectiveOn')}
          isRequired
          minValue={parseDate(min)}
          maxValue={parseDate(last < min ? min : last)}
          value={date ? parseDate(date) : null}
          onChange={(v) => {
            setDate(v ? v.toString() : '');
          }}
        />
        <TextField
          label={t('lifecycle.reason')}
          helperText={t('lifecycle.reasonHelp')}
          isRequired
          value={reason}
          onChange={setReason}
          {...(touched && reasonMissing ? { errorMessage: t('lifecycle.reasonRequired') } : {})}
        />
        <TextField
          label={t('lifecycle.evidence')}
          helperText={t('lifecycle.evidenceHelp')}
          value={evidence}
          onChange={setEvidence}
        />
      </CheckAndConfirm>
    </>
  );
}

/** Athens calendar date of the term start. */
function changeInstantDate(instant: string): string {
  return athensToday(new Date(instant));
}
