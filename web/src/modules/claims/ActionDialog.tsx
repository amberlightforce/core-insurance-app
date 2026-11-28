import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

import { Dialog } from '../../design-system';
import { ProblemBanner } from '../staff/ProblemBanner';
import styles from '../staff/staff.module.css';

export interface ActionDialogProps {
  title: string;
  lead: string;
  submitLabel: string;
  failedTitle: string;
  tone?: 'brand' | 'danger' | 'warning';
  isBusy: boolean;
  /** The mutation's error: shown in place with the server's explanation, the dialog stays open. */
  error: unknown;
  onSubmit: () => void;
  onClose: () => void;
  children?: ReactNode;
}

/** Shared shell of the claim and exposure command dialogs: lead text, fields, and the API's own problem in place. */
export function ActionDialog(props: ActionDialogProps) {
  const { t } = useTranslation('claims');
  const { tone = 'brand' } = props;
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
      cancelLabel={t('actions.cancel')}
      primaryAction={{
        label: props.submitLabel,
        variant: tone === 'danger' ? 'danger' : 'primary',
        onAction: props.onSubmit,
      }}
    >
      <div className={styles.stack}>
        <p>{props.lead}</p>
        {props.children}
        {props.error ? <ProblemBanner error={props.error} title={props.failedTitle} /> : null}
      </div>
    </Dialog>
  );
}
