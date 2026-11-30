import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Checkbox, Select, TextField, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import {
  useCloseRequest,
  useReplyRequest,
  useRequestInfo,
  useSubmitRequest,
  useToComplaint,
  useWithdrawRequest,
  type WorkRequest,
} from './api';

const textMax = 4000;

export type TextAction = 'reply' | 'requestInfo' | 'withdraw' | 'close';

interface DialogProps {
  request: WorkRequest;
  onClose: () => void;
}

/** Reply, request for information, withdrawal and closure: one text (a reason for withdraw and close) and, for close, the outcome. */
export function TextActionDialog({
  action,
  request,
  onClose,
}: DialogProps & { action: TextAction }) {
  const { t } = useTranslation('work');
  const { keyFor, release } = useIdempotencyKey();
  const reply = useReplyRequest();
  const info = useRequestInfo();
  const withdraw = useWithdrawRequest();
  const close = useCloseRequest();
  const mutation = { reply, requestInfo: info, withdraw, close }[action];
  const [text, setText] = useState('');
  const [outcome, setOutcome] = useState<'CLOSED' | 'REJECTED'>('CLOSED');
  const [tried, setTried] = useState(false);
  // The API wants a reason to close an unanswered request or to reject one; replies and requests for information always need text.
  const textRequired =
    action === 'reply' ||
    action === 'requestInfo' ||
    (action === 'close' && (request.status !== 'ANSWERED' || outcome === 'REJECTED'));
  const danger = action === 'withdraw' || (action === 'close' && outcome === 'REJECTED');

  const submit = async () => {
    setTried(true);
    if (textRequired && text.trim() === '') return;
    const body = {
      id: request.id,
      text: text.trim(),
      ...(action === 'close' ? { outcome } : {}),
    };
    try {
      await mutation.mutateAsync({ body, key: keyFor(body) });
      release();
      announce(t(`requests.${action}.done`, { number: request.number }));
      onClose();
    } catch {
      // Shown in place; the text stays for the retry.
    }
  };

  return (
    <ActionDialog
      title={t(`requests.${action}.title`)}
      lead={t(`requests.${action}.lead`, { number: request.number })}
      submitLabel={t(`requests.${action}.submit`)}
      failedTitle={t(`requests.${action}.failed`)}
      tone={danger ? 'danger' : 'brand'}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      {action === 'close' ? (
        <Select
          label={t('requests.close.outcome')}
          options={[
            { id: 'CLOSED', label: t('requests.final.CLOSED') },
            { id: 'REJECTED', label: t('requests.final.REJECTED') },
          ]}
          value={outcome}
          onChange={(v) => {
            if (v === 'CLOSED' || v === 'REJECTED') setOutcome(v);
          }}
        />
      ) : null}
      <TextField
        label={t(
          action === 'reply' || action === 'requestInfo' ? 'requests.text' : 'requests.reason',
        )}
        isRequired={textRequired}
        multiline
        maxLength={textMax}
        value={text}
        onChange={setText}
        errorMessage={
          tried && textRequired && text.trim() === '' ? t('requests.errors.text') : undefined
        }
      />
    </ActionDialog>
  );
}

/** Opens a complaint in compliance from the request and closes it (manager roles). */
export function ComplaintDialog({ request, onClose }: DialogProps) {
  const { t } = useTranslation('work');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useToComplaint();
  const [description, setDescription] = useState(request.body);
  const [vulnerable, setVulnerable] = useState(false);

  const submit = async () => {
    const body = {
      id: request.id,
      ...(description.trim() ? { description: description.trim() } : {}),
      ...(vulnerable ? { vulnerable: true } : {}),
    };
    try {
      await mutation.mutateAsync({ body, key: keyFor(body) });
      release();
      announce(t('requests.complaint.done', { number: request.number }));
      onClose();
    } catch {
      // Shown in place.
    }
  };

  return (
    <ActionDialog
      title={t('requests.complaint.title')}
      lead={t('requests.complaint.lead', { number: request.number })}
      submitLabel={t('requests.complaint.submit')}
      failedTitle={t('requests.complaint.failed')}
      tone="warning"
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <TextField
        label={t('requests.complaint.description')}
        multiline
        maxLength={textMax}
        value={description}
        onChange={setDescription}
      />
      <Checkbox isSelected={vulnerable} onChange={setVulnerable}>
        {t('requests.complaint.vulnerable')}
      </Checkbox>
    </ActionDialog>
  );
}

const typePattern = /^[A-Z][A-Z0-9_]{1,63}$/;
const objectPattern = /^[A-Z]{3}\/[A-Za-z0-9]+\/.+$/;

/** A new request about a business object (wrk.Request.submit); the object reference is MOD/Type/id. */
export function NewRequestDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation('work');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useSubmitRequest();
  const [requestType, setRequestType] = useState('');
  const [objectRef, setObjectRef] = useState('');
  const [subject, setSubject] = useState('');
  const [body, setBody] = useState('');
  const [tried, setTried] = useState(false);
  const typeValue = requestType.trim().toUpperCase();
  const invalid = {
    type: !typePattern.test(typeValue),
    object: !objectPattern.test(objectRef.trim()),
    subject: subject.trim() === '',
    body: body.trim() === '',
  };

  const submit = async () => {
    setTried(true);
    if (Object.values(invalid).some(Boolean)) return;
    const payload = {
      requestType: typeValue,
      objectRef: objectRef.trim(),
      subject: subject.trim(),
      body: body.trim(),
    };
    try {
      const response = await mutation.mutateAsync({ body: payload, key: keyFor(payload) });
      release();
      announce(t('requests.new.done', { number: response.request.number }));
      onClose();
    } catch {
      // Shown in place.
    }
  };

  return (
    <ActionDialog
      title={t('requests.new.title')}
      lead={t('requests.new.lead')}
      submitLabel={t('requests.new.submit')}
      failedTitle={t('requests.new.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <TextField
        label={t('requests.new.type')}
        helperText={t('requests.new.typeHint')}
        isRequired
        value={requestType}
        onChange={setRequestType}
        errorMessage={tried && invalid.type ? t('requests.errors.type') : undefined}
      />
      <TextField
        label={t('requests.new.object')}
        helperText={t('requests.new.objectHint')}
        isRequired
        value={objectRef}
        onChange={setObjectRef}
        errorMessage={tried && invalid.object ? t('requests.errors.object') : undefined}
      />
      <TextField
        label={t('requests.new.subject')}
        isRequired
        maxLength={200}
        value={subject}
        onChange={setSubject}
        errorMessage={tried && invalid.subject ? t('requests.errors.subject') : undefined}
      />
      <TextField
        label={t('requests.new.body')}
        isRequired
        multiline
        maxLength={textMax}
        value={body}
        onChange={setBody}
        errorMessage={tried && invalid.body ? t('requests.errors.text') : undefined}
      />
    </ActionDialog>
  );
}
