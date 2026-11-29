import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

import { Dialog } from '../../design-system';
import styles from './Migration.module.css';
import { ProblemBanner } from './ProblemBanner';

export interface CommandDialogProps {
  title: string;
  lead: string;
  submitLabel: string;
  tone?: 'brand' | 'danger' | 'warning';
  isBusy: boolean;
  /** The mutation's error: shown in place with the server's explanation, the dialog stays open. */
  error: unknown;
  onSubmit: () => void;
  onClose: () => void;
  children?: ReactNode;
}

/** Shell of the migration command dialogs (same pattern as the claims ActionDialog): lead, fields, the API's problem in place. */
export function CommandDialog(props: CommandDialogProps) {
  const { t } = useTranslation('migration');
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
        {props.error ? <ProblemBanner error={props.error} /> : null}
      </div>
    </Dialog>
  );
}
