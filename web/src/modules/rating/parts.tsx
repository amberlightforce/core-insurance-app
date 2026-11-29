import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import { Dialog, StatusPill, announce, cx, toast } from '../../design-system';
import { ProblemBanner } from '../staff/ProblemBanner';
import staff from '../staff/staff.module.css';
import { isIllustrative } from './api';
import styles from './Rating.module.css';

type Semantic = 'disabled' | 'pending-approval' | 'info' | 'success' | 'warning' | 'error';

const lifecycleSemantic: Record<string, Semantic> = {
  DRAFT: 'disabled',
  SUBMITTED: 'pending-approval',
  APPROVED: 'info',
  SCHEDULED: 'info',
  ACTIVE: 'success',
  SUPERSEDED: 'disabled',
  WITHDRAWN: 'error',
};

export function LifecyclePill({ lifecycle }: { lifecycle: string }) {
  const { t } = useTranslation('rating');
  return (
    <StatusPill
      semantic={lifecycleSemantic[lifecycle] ?? 'disabled'}
      text={t(`lifecycle.${lifecycle}`, { defaultValue: lifecycle })}
    />
  );
}

/** The ILLUSTRATIVE pill: made-up tariff data that must never price a real policy (D-SLC-04). */
export function DataStatusPill({ dataStatus }: { dataStatus: string | undefined }) {
  const { t } = useTranslation('rating');
  if (!dataStatus) return null;
  return isIllustrative(dataStatus) ? (
    <StatusPill semantic="warning" text={t('dataStatus.illustrative')} />
  ) : (
    <StatusPill semantic="success" text={t('dataStatus.approved')} />
  );
}

/** A hash shown in mono, wrapped on narrow screens, with a short form for tables. */
export function Hash({ value, short = false }: { value: string; short?: boolean }) {
  return (
    <span className={cx('ds-mono', styles.hash)} title={value}>
      {short ? `${value.slice(0, 10)}…` : value}
    </span>
  );
}

export interface CommandDialogProps {
  title: string;
  lead: string;
  submitLabel: string;
  doneLabel: string;
  tone?: 'brand' | 'danger' | 'warning';
  /** Runs the command; rejects with the API problem. Return the body to key the idempotency on. */
  run: (key: string) => Promise<unknown>;
  payload: unknown;
  /** False while the form is incomplete. */
  valid: boolean;
  onInvalid: () => void;
  isBusy: boolean;
  error: unknown;
  onClose: () => void;
  children?: ReactNode;
}

/** Shell of the release dialogs (pattern of claims/ActionDialog): lead, fields, the API's own problem in place. */
export function CommandDialog(props: CommandDialogProps) {
  const { t } = useTranslation('rating');
  const { keyFor, release } = useIdempotencyKey();
  const tone = props.tone ?? 'brand';
  const submit = async () => {
    if (!props.valid) {
      props.onInvalid();
      return;
    }
    try {
      await props.run(keyFor(props.payload));
      release();
      announce(props.doneLabel);
      toast.success({ title: props.doneLabel });
      props.onClose();
    } catch {
      // Shown in the dialog; the input is kept for the retry.
    }
  };
  return (
    <Dialog
      isOpen
      title={props.title}
      size="md"
      tone={tone}
      closeOnAction={false}
      isBusy={props.isBusy}
      onOpenChange={(open) => {
        if (!open) props.onClose();
      }}
      onCancel={props.onClose}
      cancelLabel={t('common.cancel')}
      primaryAction={{
        label: props.submitLabel,
        variant: tone === 'danger' ? 'danger' : 'primary',
        onAction: () => void submit(),
      }}
    >
      <div className={staff.stack}>
        <p>{props.lead}</p>
        {props.children}
        {props.error ? <ProblemBanner error={props.error} title={t('common.failed')} /> : null}
      </div>
    </Dialog>
  );
}
