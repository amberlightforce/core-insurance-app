import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import { Banner, Button, Dialog, TextField, announce } from '../../design-system';
import { useDevSession } from '../../dev-auth/devAuth';
import { ProblemBanner } from '../staff/ProblemBanner';
import styles from '../staff/staff.module.css';
import { useFormat } from '../staff/useFormat';
import {
  reprintPending,
  useDecideReprint,
  usePendingReprint,
  useReprint,
  type ReprintLink,
} from './api';
import local from './documents.module.css';

/** Role that holds doc.Document.decideReprint (permissions/doc.json). */
const decideRole = 'Platform.Admin';

type Decision = 'APPROVE' | 'REJECT';

function DecideDialog({
  requestId,
  decision,
  onClose,
  onDone,
}: {
  requestId: string;
  decision: Decision;
  onClose: () => void;
  onDone: (status: string) => void;
}) {
  const { t } = useTranslation('documents');
  const { keyFor, release } = useIdempotencyKey();
  const [comment, setComment] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = useDecideReprint((status) => {
    release();
    onDone(status);
  });
  const valid = comment.trim().length >= 3;
  const approve = decision === 'APPROVE';
  const submit = async () => {
    setTried(true);
    if (!valid) return;
    const input = { approvalRequestId: requestId, decision, comment: comment.trim() };
    try {
      await mutation.mutateAsync({ ...input, key: keyFor(input) });
    } catch {
      // Shown below with the server's explanation (for example: the maker may not decide); the dialog stays open.
    }
  };
  return (
    <Dialog
      isOpen
      title={t(approve ? 'reprint.decide.approveTitle' : 'reprint.decide.rejectTitle')}
      size="md"
      tone={approve ? 'brand' : 'danger'}
      closeOnAction={false}
      isBusy={mutation.isPending}
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      onCancel={onClose}
      cancelLabel={t('lifecycle.cancel')}
      primaryAction={{
        label: t(approve ? 'reprint.decide.approve' : 'reprint.decide.reject'),
        variant: approve ? 'primary' : 'danger',
        onAction: submit,
      }}
    >
      <div className={local.dialogForm}>
        <p>{t(approve ? 'reprint.decide.approveLead' : 'reprint.decide.rejectLead')}</p>
        <TextField
          label={t('reprint.decide.comment')}
          isRequired
          value={comment}
          onChange={setComment}
          errorMessage={tried && !valid ? t('reprint.reasonInvalid') : undefined}
        />
        {mutation.isError ? (
          <ProblemBanner error={mutation.error} title={t('reprint.decide.failed')} />
        ) : null}
      </div>
    </Dialog>
  );
}

/**
 * Reprint (doc.Document.reprint): a reason is required; one Idempotency-Key per submission, reused on retry. A
 * statutory notice is not reprinted at once: the request waits for a second person (BO-DOC-03). The maker sees the
 * pending state; a user who holds the decide permission and is not the maker sees the waiting request and approves or
 * rejects it with a comment (doc.Document.decideReprint).
 */
export function ReprintPanel({ documentId }: { documentId: string }) {
  const { t } = useTranslation('documents');
  const fmt = useFormat();
  const roles = useDevSession()?.user.roles ?? [];
  const canDecide = roles.includes(decideRole);
  const { keyFor, release } = useIdempotencyKey();
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const [link, setLink] = useState<ReprintLink | null>(null);
  const [decision, setDecision] = useState<Decision | null>(null);
  const [decided, setDecided] = useState<string | null>(null);
  const waiting = usePendingReprint(documentId, canDecide);
  const mutation = useReprint(documentId, (result) => {
    release();
    setLink(result);
    setReason('');
    setTried(false);
    announce(t(result.status === reprintPending ? 'reprint.pending.title' : 'reprint.done'));
  });
  const valid = reason.trim().length >= 3;
  const request = waiting.data ?? null;
  const pendingLink = link?.status === reprintPending ? link : null;

  return (
    <div className={styles.stack}>
      <form
        noValidate
        className={styles.stack}
        aria-label={t('reprint.title')}
        onSubmit={(event) => {
          event.preventDefault();
          setTried(true);
          setLink(null);
          if (!valid) return;
          mutation.mutate({
            reason: reason.trim(),
            key: keyFor({ documentId, reason: reason.trim() }),
          });
        }}
      >
        <p className={styles.muted}>{t('reprint.lead')}</p>
        <TextField
          label={t('reprint.reason')}
          isRequired
          value={reason}
          onChange={setReason}
          errorMessage={tried && !valid ? t('reprint.reasonInvalid') : undefined}
        />
        {mutation.isError ? (
          <ProblemBanner error={mutation.error} title={t('reprint.failed')} />
        ) : null}
        <div className={styles.actions}>
          <Button type="submit" variant="primary" isLoading={mutation.isPending}>
            {t('reprint.submit')}
          </Button>
        </div>
      </form>
      {link && !pendingLink ? (
        <Banner variant="success" live="status" title={t('reprint.done')}>
          {t('reprint.doneBody')}
        </Banner>
      ) : null}
      {pendingLink ? (
        <Banner variant="warning" live="status" title={t('reprint.pending.title')}>
          <p>{t('reprint.pending.body')}</p>
          {pendingLink.approvalRequestId ? (
            <p>
              {t('reprint.pending.request')}{' '}
              <span className="ds-mono">{pendingLink.approvalRequestId}</span>
            </p>
          ) : null}
        </Banner>
      ) : null}
      {decided ? (
        <Banner variant="success" live="status" title={t(`reprint.decide.done.${decided}`)}>
          {t(`reprint.decide.doneBody.${decided}`)}
        </Banner>
      ) : null}
      {request ? (
        <Banner variant="warning" live="none" title={t('reprint.waiting.title')}>
          <div className={styles.stack}>
            <p>
              {t('reprint.waiting.body', { when: fmt.dateTime(request.requestedAt) })}
              {request.reason ? ` ${t('reprint.waiting.reason', { reason: request.reason })}` : ''}
            </p>
            <div className={local.actionRow}>
              <Button
                variant="primary"
                onPress={() => {
                  setDecision('APPROVE');
                }}
              >
                {t('reprint.decide.approve')}
              </Button>
              <Button
                variant="danger"
                onPress={() => {
                  setDecision('REJECT');
                }}
              >
                {t('reprint.decide.reject')}
              </Button>
            </div>
          </div>
        </Banner>
      ) : null}
      {decision && request ? (
        <DecideDialog
          requestId={request.requestId}
          decision={decision}
          onClose={() => {
            setDecision(null);
          }}
          onDone={(status) => {
            const outcome = status === 'APPROVED' ? 'APPROVED' : 'REJECTED';
            setDecision(null);
            setDecided(outcome);
            announce(t(`reprint.decide.done.${outcome}`));
          }}
        />
      ) : null}
    </div>
  );
}
