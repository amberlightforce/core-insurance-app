import { parseDate } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import type { PolicyGetResponse } from '../../../api/types';
import {
  DatePicker,
  KeyValueList,
  LoadingState,
  SegmentedControl,
  TextField,
} from '../../../design-system';
import { athensToday } from '../../quote/time';
import { QueryView } from '../../staff/QueryView';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { reinstate, useStatusModel } from '../lifecycle/api';
import { CheckAndConfirm, LifecycleHeader, NotAvailable } from '../lifecycle/LifecycleShell';
import { cancelledAtOf, termCanFire } from '../lifecycle/model';
import { athensDateOf, changeInstant } from './logic';
import { useServicingPolicy } from './useServicingPolicy';

type ReinstatementType = 'NO_LAPSE' | 'WITH_LAPSE';

/** Reinstatement (SCR-POL-15): re-open a cancelled term inside the window, with or without a lapse in cover. */
export function ReinstatePage() {
  const { policyId = '' } = useParams();
  const policy = useServicingPolicy(policyId);
  return (
    <div className={styles.page}>
      <QueryView query={policy}>{(data) => <ReinstateForm key={policyId} data={data} />}</QueryView>
    </div>
  );
}

function ReinstateForm({ data }: { data: PolicyGetResponse }) {
  const { t } = useTranslation('policy');
  const fmt = useFormat();
  const model = useStatusModel();
  const { policy, term } = data;
  const [type, setType] = useState<ReinstatementType>('NO_LAPSE');
  const [date, setDate] = useState('');
  const [reason, setReason] = useState('');
  const [touched, setTouched] = useState(false);

  const cancelledAt = cancelledAtOf(data.transactions);
  const first = cancelledAt ? athensDateOf(cancelledAt) : undefined;
  const today = athensToday();
  const allowed = term !== undefined && termCanFire(model.data, term.state, 'Reinstate');
  const lapse = type === 'WITH_LAPSE';
  const reasonMissing = reason.trim() === '';
  const dateMissing = lapse && date === '';

  const header = (
    <LifecycleHeader
      data={data}
      overline={t('lifecycle.reinstate.overline')}
      title={t('lifecycle.reinstate.title')}
    />
  );
  if (model.isPending) {
    return (
      <>
        {header}
        <LoadingState immediate>{t('lifecycle.loading')}</LoadingState>
      </>
    );
  }
  if (!term || !allowed) {
    return (
      <>
        {header}
        <NotAvailable
          policyId={policy.policyId}
          title={t('lifecycle.reinstate.unavailable.title')}
          body={t('lifecycle.reinstate.unavailable.body')}
        />
      </>
    );
  }

  const build = () => {
    setTouched(true);
    if (reasonMissing || dateMissing) return null;
    return {
      termId: term.termId,
      type,
      reason: reason.trim(),
      ...(lapse ? { effectiveAt: changeInstant(date) } : {}),
    };
  };

  return (
    <>
      {header}
      <CheckAndConfirm
        policyId={policy.policyId}
        build={build}
        formKey={`${type}|${date}|${reason}`}
        run={(request, key, dryRun) => reinstate(request, key, dryRun)}
        texts={{
          check: t('lifecycle.check'),
          checked: t('lifecycle.reinstate.checked'),
          checkedBody: t('lifecycle.reinstate.checkedBody'),
          commit: t('lifecycle.reinstate.commit'),
          dialogTitle: t('lifecycle.reinstate.dialog.title'),
          dialogBody: t('lifecycle.reinstate.dialog.body'),
          dialogCheck: t('lifecycle.reinstate.dialog.check'),
          done: t('lifecycle.reinstate.done'),
          doneBody: t('lifecycle.reinstate.doneBody'),
          failed: t('lifecycle.reinstate.failed'),
        }}
      >
        <KeyValueList
          aria-label={t('lifecycle.reinstate.facts')}
          items={[
            {
              id: 'cancelled',
              label: t('lifecycle.reinstate.cancelledOn'),
              value: cancelledAt ? fmt.date(cancelledAt) : null,
            },
          ]}
        />
        <SegmentedControl
          label={t('lifecycle.reinstate.type')}
          value={type}
          onChange={(v) => {
            setType(v as ReinstatementType);
          }}
          options={[
            { id: 'NO_LAPSE', label: t('lifecycle.reinstate.types.NO_LAPSE') },
            { id: 'WITH_LAPSE', label: t('lifecycle.reinstate.types.WITH_LAPSE') },
          ]}
        />
        <p className={styles.muted}>
          {t(lapse ? 'lifecycle.reinstate.lapseHelp' : 'lifecycle.reinstate.noLapseHelp')}
        </p>
        {lapse ? (
          <DatePicker
            label={t('lifecycle.reinstate.coverFrom')}
            isRequired
            minValue={parseDate(first ? addOne(first) : today)}
            maxValue={parseDate(today)}
            value={date ? parseDate(date) : null}
            onChange={(v) => {
              setDate(v ? v.toString() : '');
            }}
            {...(touched && dateMissing
              ? { errorMessage: t('lifecycle.reinstate.coverFromRequired') }
              : {})}
          />
        ) : null}
        <TextField
          label={t('lifecycle.reason')}
          helperText={t('lifecycle.reasonHelp')}
          isRequired
          value={reason}
          onChange={setReason}
          {...(touched && reasonMissing ? { errorMessage: t('lifecycle.reasonRequired') } : {})}
        />
      </CheckAndConfirm>
    </>
  );
}

function addOne(date: string): string {
  const [y = 0, m = 1, d = 1] = date.split('-').map(Number);
  return new Date(Date.UTC(y, m - 1, d + 1)).toISOString().slice(0, 10);
}
