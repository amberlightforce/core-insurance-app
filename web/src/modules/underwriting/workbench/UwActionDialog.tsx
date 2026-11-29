import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

import { Dialog } from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import styles from './Workbench.module.css';

export interface UwActionDialogProps {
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

/** Shell of the referral command dialogs (same shape as the claims `ActionDialog`): the API's own problem in place. */
export function UwActionDialog(props: UwActionDialogProps) {
  const { t } = useTranslation('underwriting');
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
      cancelLabel={t('decision.cancel')}
      primaryAction={{
        label: props.submitLabel,
        variant: tone === 'danger' ? 'danger' : 'primary',
        onAction: props.onSubmit,
      }}
    >
      <div className={styles.dialogStack}>
        <p>{props.lead}</p>
        {props.children}
        {props.error ? <ProblemBanner error={props.error} title={props.failedTitle} /> : null}
      </div>
    </Dialog>
  );
}
