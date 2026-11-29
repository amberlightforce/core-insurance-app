import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Dialog, Select, TextField, announce, toast } from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import styles from '../submissions/Submissions.module.css';
import { parseImportLines } from './parseImport';
import { useEnfiaCommand, type EnfiaCommand, type EnfiaConfirmationView } from './api';

export type EnfiaAction =
  | { kind: 'import' }
  | { kind: 'propose'; batchId?: string; ids: string[] }
  | { kind: 'decide'; row: EnfiaConfirmationView }
  | { kind: 'transmit'; ids: string[] };

const year = /^\d{4}$/;

/** One ENFIA command in a dialog; the server decides what is allowed (decider is not the transmitter, rules). */
export function EnfiaDialog({ action, onClose }: { action: EnfiaAction; onClose: () => void }) {
  const { t } = useTranslation('compliance');
  const { keyFor, release } = useIdempotencyKey();
  const run = useEnfiaCommand();
  const k = action.kind;
  const [refYear, setRefYear] = useState('');
  const [lines, setLines] = useState('');
  const [decision, setDecision] = useState('CONFIRM');
  const [reason, setReason] = useState('');
  const [policy, setPolicy] = useState('');
  const [channel, setChannel] = useState('MANUAL_PORTAL');
  const [ack, setAck] = useState('');
  const [tried, setTried] = useState(false);

  const items = k === 'import' ? parseImportLines(lines) : [];
  const errors = {
    year: k === 'import' && !year.test(refYear.trim()),
    lines: k === 'import' && (items === null || items.length === 0),
    reason: k === 'decide' && decision === 'DECLINE' && reason.trim() === '',
    channel: k === 'transmit' && channel.trim() === '',
  };
  const invalid = Object.values(errors).some(Boolean);

  const build = (): EnfiaCommand => {
    switch (action.kind) {
      case 'import':
        return { name: 'import', body: { referenceYear: Number(refYear.trim()), items } };
      case 'propose':
        return {
          name: 'propose',
          body: action.batchId ? { batchId: action.batchId } : { ids: action.ids },
        };
      case 'decide':
        return {
          name: 'decide',
          body: {
            decisions: [
              {
                id: action.row.confirmationId,
                decision,
                ...(reason.trim() ? { reason: reason.trim() } : {}),
                ...(policy.trim() ? { policyNumber: policy.trim() } : {}),
              },
            ],
          },
        };
      case 'transmit':
        return {
          name: 'transmit',
          body: {
            ids: action.ids,
            channel: channel.trim(),
            ...(ack.trim() ? { acknowledgementReference: ack.trim() } : {}),
          },
        };
    }
  };

  const submit = async () => {
    setTried(true);
    if (invalid) return;
    const command = build();
    await run.mutateAsync({ command, key: keyFor(command) });
    release();
    const done = t(`returns.enfia.actions.${k}.done`);
    announce(done);
    toast.success({ title: done });
    onClose();
  };

  return (
    <Dialog
      isOpen
      title={t(`returns.enfia.actions.${k}.title`)}
      size="md"
      tone="brand"
      closeOnAction={false}
      isBusy={run.isPending}
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      onCancel={onClose}
      cancelLabel={t('returns.actions.cancelButton')}
      primaryAction={{ label: t(`returns.enfia.actions.${k}.submit`), onAction: submit }}
    >
      <div className={styles.form}>
        <p>{t(`returns.enfia.actions.${k}.lead`)}</p>
        {action.kind === 'import' ? (
          <>
            <TextField
              label={t('returns.enfia.year')}
              isRequired
              mono
              value={refYear}
              onChange={setRefYear}
              errorMessage={tried && errors.year ? t('returns.yearInvalid') : undefined}
            />
            <TextField
              label={t('returns.enfia.importLines')}
              helperText={t('returns.enfia.importHelp')}
              isRequired
              mono
              multiline
              minRows={4}
              value={lines}
              onChange={setLines}
              errorMessage={tried && errors.lines ? t('returns.enfia.importInvalid') : undefined}
            />
          </>
        ) : null}
        {action.kind === 'propose' || action.kind === 'transmit' ? (
          <p className="ds-caption">
            {t('returns.enfia.count', {
              count: action.kind === 'propose' && action.batchId ? 0 : action.ids.length,
            })}
          </p>
        ) : null}
        {action.kind === 'decide' ? (
          <>
            <p className="ds-caption">
              <span className="ds-mono">{action.row.taxpayerAfmMasked}</span> ·{' '}
              <span className="ds-mono">{action.row.propertyId}</span>
            </p>
            <Select
              label={t('returns.enfia.decision')}
              options={['CONFIRM', 'DECLINE'].map((o) => ({
                id: o,
                label: t(`returns.enfia.proposal.${o}`),
              }))}
              value={decision}
              onChange={(v) => {
                if (v) setDecision(v);
              }}
            />
            <TextField
              label={t('returns.enfia.policy')}
              helperText={t('returns.enfia.policyHelp')}
              mono
              value={policy}
              onChange={setPolicy}
            />
            <TextField
              label={t('returns.enfia.reason')}
              isRequired={decision === 'DECLINE'}
              multiline
              minRows={2}
              value={reason}
              onChange={setReason}
              errorMessage={tried && errors.reason ? t('returns.required') : undefined}
            />
          </>
        ) : null}
        {action.kind === 'transmit' ? (
          <>
            <TextField
              label={t('returns.filing.channel')}
              isRequired
              value={channel}
              onChange={setChannel}
              errorMessage={tried && errors.channel ? t('returns.required') : undefined}
            />
            <TextField label={t('returns.enfia.ack')} mono value={ack} onChange={setAck} />
          </>
        ) : null}
        {run.isError ? <ProblemBanner error={run.error} /> : null}
      </div>
    </Dialog>
  );
}
