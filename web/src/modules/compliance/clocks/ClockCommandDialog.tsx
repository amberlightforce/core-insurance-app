import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Dialog, Select, TextField, announce, toast } from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import staff from '../../staff/staff.module.css';
import {
  extensionPeriods,
  stopOutcomes,
  useClockCommand,
  type ClockCommandName,
  type ClockDef,
  type ClockInstance,
} from './api';

export type ClockAction = ClockCommandName;

const trimmed = (v: string): string | undefined => (v.trim() === '' ? undefined : v.trim());

/**
 * One dialog for the five clock commands: lead, the fields the command needs, the API's own problem in place with the
 * dialog kept open. One Idempotency-Key per attempt, reused while the body is unchanged (retry replays the outcome).
 * Extend takes a required note for the approver, cancel a required reason; pause, resume and stop take what the
 * contract allows.
 */
export function ClockCommandDialog({
  action,
  clock,
  def,
  onClose,
}: {
  action: ClockAction;
  clock: ClockInstance;
  def: ClockDef | undefined;
  onClose: () => void;
}) {
  const { t } = useTranslation('compliance');
  const { keyFor, release } = useIdempotencyKey();
  const run = useClockCommand();
  const [reason, setReason] = useState('');
  const [period, setPeriod] = useState<string>(extensionPeriods[0]);
  const [outcome, setOutcome] = useState<string>(stopOutcomes[0]);
  const [tried, setTried] = useState(false);

  const reasonRequired = action === 'extend' || action === 'cancel';
  const missing = reasonRequired && !trimmed(reason);
  const tone = action === 'cancel' ? 'danger' : 'brand';
  const label = t(`clocks.actions.${action}.submit`);
  const done = t(`clocks.actions.${action}.done`, { code: clock.clockCode });

  const body = (): Record<string, unknown> => {
    const base: Record<string, unknown> = { instanceId: clock.instanceId };
    const note = trimmed(reason);
    if (action === 'stop') return { ...base, outcome, stopTime: new Date().toISOString() };
    if (action === 'extend') return { ...base, extension: period, reason: note };
    return note ? { ...base, reason: note } : base;
  };

  const submit = async () => {
    if (missing) {
      setTried(true);
      return;
    }
    const payload = body();
    try {
      await run.mutateAsync({ name: action, body: payload, key: keyFor({ action, payload }) });
      release();
      announce(done);
      toast.success({ title: done, description: clock.clockCode });
      onClose();
    } catch {
      // Shown in the dialog; the input is kept for the retry.
    }
  };

  return (
    <Dialog
      isOpen
      title={t(`clocks.actions.${action}.title`)}
      size="md"
      tone={tone}
      closeOnAction={false}
      isBusy={run.isPending}
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      onCancel={onClose}
      cancelLabel={t('clocks.actions.dismiss')}
      primaryAction={{
        label,
        variant: tone === 'danger' ? 'danger' : 'primary',
        onAction: () => void submit(),
      }}
    >
      <div className={staff.stack}>
        <p>{t(`clocks.actions.${action}.lead`, { code: clock.clockCode })}</p>
        {action === 'extend' ? (
          <Select
            label={t('clocks.actions.extend.period')}
            options={extensionPeriods.map((p) => ({ id: p, label: t(`clocks.period.${p}`) }))}
            value={period}
            onChange={(v) => {
              if (v) setPeriod(v);
            }}
          />
        ) : null}
        {action === 'extend' && def?.extendable === false ? (
          <p className="ds-caption">{t('clocks.actions.extend.notExtendable')}</p>
        ) : null}
        {action === 'stop' ? (
          <Select
            label={t('clocks.actions.stop.outcome')}
            options={stopOutcomes.map((o) => ({ id: o, label: t(`clocks.outcome.${o}`) }))}
            value={outcome}
            onChange={(v) => {
              if (v) setOutcome(v);
            }}
          />
        ) : null}
        <TextField
          label={t(action === 'extend' ? 'clocks.actions.approverNote' : 'clocks.actions.reason')}
          helperText={t(
            action === 'extend' ? 'clocks.actions.approverNoteHelp' : 'clocks.actions.reasonHelp',
          )}
          isRequired={reasonRequired}
          multiline
          minRows={2}
          value={reason}
          onChange={setReason}
          errorMessage={tried && missing ? t('clocks.actions.required') : undefined}
        />
        {run.isError ? (
          <ProblemBanner error={run.error} title={t('clocks.actions.failed')} />
        ) : null}
      </div>
    </Dialog>
  );
}
