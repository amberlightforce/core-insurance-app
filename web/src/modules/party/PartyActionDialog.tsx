import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

import { Banner, Dialog } from '../../design-system';
import { ProblemBanner } from '../staff/ProblemBanner';
import styles from '../staff/staff.module.css';
import { isStale } from './api';

export interface PartyActionDialogProps {
  title: string;
  lead?: string;
  submitLabel: string;
  failedTitle: string;
  tone?: 'brand' | 'danger';
  isBusy: boolean;
  /** The mutation's error: shown in place with the server's explanation, the dialog stays open. */
  error: unknown;
  onSubmit: () => void;
  onClose: () => void;
  children?: ReactNode;
}

/**
 * Shell of the party location dialogs (same pattern as the claim action dialogs): lead text, fields and the API's
 * own problem in place. A stale record version (PTY-ERR-STALE) is explained: the party was reloaded behind the
 * dialog, so submitting again carries the current version.
 */
export function PartyActionDialog(props: PartyActionDialogProps) {
  const { t } = useTranslation('party');
  const { tone = 'brand' } = props;
  const stale = isStale(props.error);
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
      cancelLabel={t('edit.cancel')}
      primaryAction={{
        label: props.submitLabel,
        variant: tone === 'danger' ? 'danger' : 'primary',
        onAction: props.onSubmit,
      }}
    >
      <div className={styles.stack}>
        {props.lead ? <p>{props.lead}</p> : null}
        {props.children}
        {stale ? (
          <Banner variant="warning" live="alert" title={t('edit.stale.title')}>
            {t('edit.stale.body')}
          </Banner>
        ) : props.error ? (
          <ProblemBanner error={props.error} title={props.failedTitle} />
        ) : null}
      </div>
    </Dialog>
  );
}
