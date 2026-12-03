import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Select, TextField, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import { useDecideCase, type ScreeningCase, type ScreeningDecision } from './api';

const decisions: ScreeningDecision[] = ['CLEAR', 'TRUE_MATCH'];

/** PROPOSE: the first person records Clear or True match with a rationale; a second person must approve it. */
export function ProposeDialog(props: {
  caseId: string;
  onClose: () => void;
  onDone: (updated: ScreeningCase) => void;
}) {
  const { t } = useTranslation('party');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useDecideCase();
  const [decision, setDecision] = useState<ScreeningDecision | ''>('');
  const [comment, setComment] = useState('');
  const [tried, setTried] = useState(false);
  const trueMatch = decision === 'TRUE_MATCH';
  return (
    <ActionDialog
      title={t('screening.propose.title')}
      lead={t('screening.propose.lead')}
      submitLabel={t('screening.propose.submit')}
      failedTitle={t('screening.propose.failed')}
      tone={trueMatch ? 'danger' : 'brand'}
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        setTried(true);
        if (decision === '' || comment.trim() === '') return;
        const body = {
          caseId: props.caseId,
          action: 'PROPOSE' as const,
          decision,
          comment: comment.trim(),
        };
        mutation.mutate(
          { body, key: keyFor(body) },
          {
            onSuccess: (result) => {
              release();
              announce(t('screening.propose.done'));
              props.onDone(result.case);
            },
          },
        );
      }}
    >
      <Select
        label={t('screening.decision.label')}
        value={decision === '' ? null : decision}
        onChange={(v) => {
          setDecision(v === 'CLEAR' || v === 'TRUE_MATCH' ? v : '');
        }}
        options={decisions.map((d) => ({
          id: d,
          label: t(`screening.decision.${d}`),
          description: t(`screening.decision.${d}Help`),
        }))}
        errorMessage={tried && decision === '' ? t('screening.decision.required') : undefined}
      />
      <TextField
        label={t('screening.rationale')}
        helperText={t('screening.rationaleHelp')}
        multiline
        maxLength={500}
        value={comment}
        onChange={setComment}
        errorMessage={tried && comment.trim() === '' ? t('screening.rationaleRequired') : undefined}
      />
    </ActionDialog>
  );
}

/** APPROVE or REJECT a proposal made by someone else. A rejection needs a comment and reopens the case. */
export function ReviewDialog(props: {
  caseId: string;
  action: 'APPROVE' | 'REJECT';
  proposed: ScreeningDecision;
  onClose: () => void;
  onDone: (updated: ScreeningCase) => void;
}) {
  const { t } = useTranslation('party');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useDecideCase();
  const [comment, setComment] = useState('');
  const [tried, setTried] = useState(false);
  const reject = props.action === 'REJECT';
  const missing = reject && comment.trim() === '';
  return (
    <ActionDialog
      title={t(reject ? 'screening.reject.title' : 'screening.approve.title')}
      lead={t(reject ? 'screening.reject.lead' : 'screening.approve.lead', {
        decision: t(`screening.decision.${props.proposed}`),
      })}
      submitLabel={t(reject ? 'screening.reject.submit' : 'screening.approve.submit')}
      failedTitle={t(reject ? 'screening.reject.failed' : 'screening.approve.failed')}
      tone={reject ? 'warning' : props.proposed === 'TRUE_MATCH' ? 'danger' : 'brand'}
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        setTried(true);
        if (missing) return;
        const body = {
          caseId: props.caseId,
          action: props.action,
          ...(comment.trim() ? { comment: comment.trim() } : {}),
        };
        mutation.mutate(
          { body, key: keyFor(body) },
          {
            onSuccess: (result) => {
              release();
              announce(t(reject ? 'screening.reject.done' : 'screening.approve.done'));
              props.onDone(result.case);
            },
          },
        );
      }}
    >
      <TextField
        label={t('screening.comment')}
        helperText={reject ? t('screening.rejectHelp') : t('screening.approveHelp')}
        multiline
        maxLength={500}
        value={comment}
        onChange={setComment}
        errorMessage={tried && missing ? t('screening.rationaleRequired') : undefined}
      />
    </ActionDialog>
  );
}
