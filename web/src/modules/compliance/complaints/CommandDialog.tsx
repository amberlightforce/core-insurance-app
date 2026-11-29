import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Dialog, announce, toast } from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import staff from '../../staff/staff.module.css';
import { useComplaintCommand, type ComplaintCommandName } from './api';

export interface CommandDialogProps {
  name: ComplaintCommandName;
  title: string;
  lead: string;
  submitLabel: string;
  /** What is announced and toasted on success. */
  doneLabel: string;
  number: string;
  tone?: 'brand' | 'danger' | 'warning';
  /** The request body, or null while the form is incomplete (the dialog then marks the fields). */
  buildBody: () => Record<string, unknown> | null;
  onInvalid?: () => void;
  onClose: () => void;
  children?: ReactNode;
}

/**
 * Shell of the complaint command dialogs (pattern of claims/ActionDialog): lead text, the fields, and the API's own
 * problem in place with the dialog kept open. One Idempotency-Key per attempt, reused while the body is unchanged so
 * a retry after a timeout replays the original outcome.
 */
export function CommandDialog(props: CommandDialogProps) {
  const { t } = useTranslation('compliance');
  const { keyFor, release } = useIdempotencyKey();
  const run = useComplaintCommand();
  const { tone = 'brand' } = props;

  const submit = async () => {
    const body = props.buildBody();
    if (!body) {
      props.onInvalid?.();
      return;
    }
    try {
      await run.mutateAsync({ name: props.name, body, key: keyFor({ n: props.name, body }) });
      release();
      announce(props.doneLabel);
      toast.success({ title: props.doneLabel, description: props.number });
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
      isBusy={run.isPending}
      onOpenChange={(open) => {
        if (!open) props.onClose();
      }}
      onCancel={props.onClose}
      cancelLabel={t('complaints.case.cancel')}
      primaryAction={{
        label: props.submitLabel,
        variant: tone === 'danger' ? 'danger' : 'primary',
        onAction: () => void submit(),
      }}
    >
      <div className={staff.stack}>
        <p>{props.lead}</p>
        {props.children}
        {run.isError ? (
          <ProblemBanner error={run.error} title={t('complaints.case.failed')} />
        ) : null}
      </div>
    </Dialog>
  );
}
