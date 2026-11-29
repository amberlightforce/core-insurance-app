import { parseDate, today } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import type { ChangeSetValidation, ProductVersionScheduleResponse } from '../../../api/types';
import { Banner, Button, DatePicker, TextField, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import { Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { useFormat } from '../../staff/useFormat';
import styles from '../../staff/staff.module.css';
import { useCancelSchedule, useScheduleRelease, useSubmitRelease } from './api';
import { WindowsNotice } from './WindowsNotice';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function Findings({ validation }: { validation: ChangeSetValidation }) {
  const { t } = useTranslation('products');
  if (validation.clean) {
    return <Banner variant="success" title={t('release.work.lintClean')} />;
  }
  return (
    <Banner
      variant="danger"
      title={t('release.work.lintFindings', { count: validation.findings.length })}
    >
      <ul>
        {validation.findings.map((f, i) => (
          <li key={`${f.code}-${String(i)}`}>
            <code>{f.code}</code> {f.message} <span className={styles.muted}>{f.path}</span>
          </li>
        ))}
      </ul>
    </Banner>
  );
}

function ScheduleDialog({ changeSetId, onClose }: { changeSetId: string; onClose: () => void }) {
  const { t } = useTranslation('products');
  const fmt = useFormat();
  const { keyFor, release } = useIdempotencyKey();
  const [activation, setActivation] = useState(today('Europe/Athens').toString());
  const [nbTo, setNbTo] = useState<string | null>(null);
  const [rnFrom, setRnFrom] = useState<string | null>(null);
  const [rnTo, setRnTo] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const [preview, setPreview] = useState<ProductVersionScheduleResponse | null>(null);
  const mutation = useScheduleRelease();

  const request = {
    changeSetId,
    activationDate: activation,
    ...(nbTo ? { newBusinessTo: nbTo } : {}),
    ...(rnFrom ? { renewalFrom: rnFrom } : {}),
    ...(rnTo ? { renewalTo: rnTo } : {}),
    reason: reason.trim(),
  };
  const run = async (dryRun: boolean) => {
    setTried(true);
    if (!reason.trim()) return;
    try {
      const res = await mutation.mutateAsync({
        request,
        dryRun,
        key: keyFor({ ...request, dryRun }),
      });
      if (dryRun) {
        setPreview(res);
      } else {
        release();
        announce(t('release.schedule.done', { version: res.schedule.version }));
        onClose();
      }
    } catch {
      // Overlap and invalid-window problems are shown in place by the dialog.
    }
  };
  const optional = (value: string | null, set: (v: string | null) => void, label: string) => (
    <DatePicker
      label={label}
      value={value ? parseDate(value) : null}
      onChange={(v) => {
        set(v ? v.toString() : null);
      }}
    />
  );

  return (
    <ActionDialog
      title={t('release.schedule.title')}
      lead={t('release.schedule.lead')}
      submitLabel={t('release.schedule.submit')}
      failedTitle={t('release.schedule.failed')}
      isBusy={mutation.isPending}
      error={null}
      onSubmit={() => void run(false)}
      onClose={onClose}
    >
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('release.schedule.failed')} />
      ) : null}
      <WindowsNotice />
      <div className={styles.grid}>
        <DatePicker
          label={t('release.schedule.activation')}
          value={parseDate(activation)}
          onChange={(v) => {
            if (v) setActivation(v.toString());
          }}
        />
        {optional(nbTo, setNbTo, t('release.schedule.newBusinessTo'))}
        {optional(rnFrom, setRnFrom, t('release.schedule.renewalFrom'))}
        {optional(rnTo, setRnTo, t('release.schedule.renewalTo'))}
      </div>
      <TextField
        label={t('release.schedule.reason')}
        isRequired
        value={reason}
        onChange={setReason}
        {...(tried && !reason.trim() ? { errorMessage: t('release.schedule.reasonRequired') } : {})}
      />
      <div className={styles.actions}>
        <Button variant="secondary" isLoading={mutation.isPending} onPress={() => void run(true)}>
          {t('release.schedule.check')}
        </Button>
      </div>
      {preview ? (
        <Banner variant="success" title={t('release.schedule.previewTitle')}>
          {t('release.schedule.preview', {
            version: preview.schedule.version,
            activation: fmt.date(preview.schedule.activationDate),
            from: fmt.date(preview.schedule.newBusinessFrom),
            to: preview.schedule.newBusinessTo
              ? fmt.date(preview.schedule.newBusinessTo)
              : t('release.schedule.open'),
          })}
        </Banner>
      ) : null}
    </ActionDialog>
  );
}

function CancelDialog({ changeSetId, onClose }: { changeSetId: string; onClose: () => void }) {
  const { t } = useTranslation('products');
  const { keyFor, release } = useIdempotencyKey();
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = useCancelSchedule();
  const submit = async () => {
    setTried(true);
    if (!reason.trim()) return;
    const request = { changeSetId, reason: reason.trim() };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('release.cancel.done'));
      onClose();
    } catch {
      // Shown in place.
    }
  };
  return (
    <ActionDialog
      title={t('release.cancel.title')}
      lead={t('release.cancel.lead')}
      submitLabel={t('release.cancel.submit')}
      failedTitle={t('release.cancel.failed')}
      tone="danger"
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <TextField
        label={t('release.cancel.reason')}
        isRequired
        value={reason}
        onChange={setReason}
        {...(tried && !reason.trim() ? { errorMessage: t('release.schedule.reasonRequired') } : {})}
      />
    </ActionDialog>
  );
}

/**
 * Release workbench for one change set: check (dry run) and submit for approval, then, once approved, schedule
 * or cancel the schedule. The change set id and record version come from the editor via the query string
 * (the API has no change-set listing yet).
 */
export function Workbench() {
  const { t } = useTranslation('products');
  const [params] = useSearchParams();
  const { keyFor, release } = useIdempotencyKey();
  const [changeSetId, setChangeSetId] = useState(params.get('changeSet') ?? '');
  const [recordVersion, setRecordVersion] = useState(params.get('recordVersion') ?? '');
  const [dialog, setDialog] = useState<'schedule' | 'cancel' | null>(null);
  const [lint, setLint] = useState<ChangeSetValidation | null>(null);
  const [submitted, setSubmitted] = useState<string | null>(null);
  const submit = useSubmitRelease();
  const id = changeSetId.trim();
  const idValid = uuid.test(id);
  const versionValid = /^\d+$/.test(recordVersion.trim());

  const run = async (dryRun: boolean) => {
    if (!idValid || !versionValid) return;
    const request = { changeSetId: id, recordVersion: Number(recordVersion) };
    try {
      const res = await submit.mutateAsync({
        request,
        dryRun,
        key: keyFor({ ...request, dryRun }),
      });
      setLint(res.validation);
      if (!dryRun) {
        release();
        setSubmitted(t('release.work.submitted', { version: res.version }));
        announce(t('release.work.submitted', { version: res.version }));
      }
    } catch {
      setLint(null);
    }
  };

  return (
    <Section title={t('release.work.title')} meta={t('release.work.meta')} family="brand">
      <div className={styles.stack}>
        <p className={styles.muted}>{t('release.work.lead')}</p>
        <div className={styles.grid}>
          <TextField
            label={t('release.work.changeSet')}
            value={changeSetId}
            onChange={setChangeSetId}
            {...(id && !idValid ? { errorMessage: t('release.work.changeSetInvalid') } : {})}
          />
          <TextField
            label={t('release.work.recordVersion')}
            helperText={t('release.work.recordVersionHelp')}
            inputMode="numeric"
            value={recordVersion}
            onChange={setRecordVersion}
            {...(recordVersion && !versionValid
              ? { errorMessage: t('release.work.recordVersionInvalid') }
              : {})}
          />
        </div>
        <div className={styles.actions}>
          <Button
            variant="secondary"
            isDisabled={!idValid || !versionValid}
            isLoading={submit.isPending}
            onPress={() => void run(true)}
          >
            {t('release.work.check')}
          </Button>
          <Button
            variant="primary"
            isDisabled={!idValid || !versionValid || (lint !== null && !lint.clean)}
            isLoading={submit.isPending}
            onPress={() => void run(false)}
          >
            {t('release.work.submit')}
          </Button>
          <Button
            variant="secondary"
            isDisabled={!idValid}
            onPress={() => {
              setDialog('schedule');
            }}
          >
            {t('release.work.schedule')}
          </Button>
          <Button
            variant="secondary"
            isDisabled={!idValid}
            onPress={() => {
              setDialog('cancel');
            }}
          >
            {t('release.work.cancel')}
          </Button>
        </div>
        {submit.isError ? (
          <ProblemBanner error={submit.error} title={t('release.work.failed')} />
        ) : null}
        {lint ? <Findings validation={lint} /> : null}
        {submitted ? <Banner variant="success" title={submitted} /> : null}
      </div>
      {dialog === 'schedule' ? (
        <ScheduleDialog
          changeSetId={id}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
      {dialog === 'cancel' ? (
        <CancelDialog
          changeSetId={id}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
    </Section>
  );
}
