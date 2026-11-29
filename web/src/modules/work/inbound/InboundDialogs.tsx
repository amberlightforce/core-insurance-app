import { useState } from 'react';
import { FileTrigger } from 'react-aria-components';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Button, Select, TextField, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import {
  documentClasses,
  maxFileBytes,
  readBase64,
  useLinkInbound,
  useRedactInbound,
  useRejectInbound,
  useSplitInbound,
  useVerifyInbound,
  type InboundDoc,
  type SplitPart,
} from './api';
import { LinkPicker, type LinkChoice } from './LinkPicker';
import styles from './inbound.module.css';

interface DialogProps {
  doc: InboundDoc;
  onClose: () => void;
}

const pageRange = /^\d+(-\d+)?(\s*,\s*\d+(-\d+)?)*$/;
const reasonMax = 1000;

/** Manual keying (D-USR-03, no OCR): document class, the keyed data and the business object the document is about. */
export function VerifyDialog({ doc, onClose }: DialogProps) {
  const { t } = useTranslation('work');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useVerifyInbound();
  const [documentClass, setDocumentClass] = useState<string | null>(
    doc.documentClass ?? doc.suggestedClass ?? null,
  );
  const [reference, setReference] = useState('');
  const [documentDate, setDocumentDate] = useState('');
  const [amount, setAmount] = useState('');
  const [notes, setNotes] = useState('');
  const [link, setLink] = useState<LinkChoice | null>(
    doc.objectRef ? { ref: doc.objectRef, label: doc.objectRef } : null,
  );
  const [tried, setTried] = useState(false);

  const submit = async () => {
    setTried(true);
    if (!documentClass || !link) return;
    const data: Record<string, string> = {};
    for (const [key, value] of Object.entries({
      referenceNumber: reference,
      documentDate,
      amount,
      notes,
    })) {
      if (value.trim()) data[key] = value.trim();
    }
    const body = {
      id: doc.id,
      documentClass,
      data,
      objectRef: link.ref,
      recordVersion: doc.recordVersion,
    };
    try {
      await mutation.mutateAsync({ body, key: keyFor(body) });
      release();
      announce(t('inbound.verify.done', { number: doc.inboundNumber }));
      onClose();
    } catch {
      // Shown in place; the keyed values stay for the retry.
    }
  };

  return (
    <ActionDialog
      title={t('inbound.verify.title')}
      lead={t('inbound.verify.lead', { number: doc.inboundNumber })}
      submitLabel={t('inbound.verify.submit')}
      failedTitle={t('inbound.verify.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <Select
        label={t('inbound.verify.documentClass')}
        isRequired
        options={documentClasses.map((c) => ({ id: c, label: t(`inbound.classes.${c}`) }))}
        value={documentClass}
        onChange={setDocumentClass}
        errorMessage={
          tried && !documentClass ? t('inbound.verify.errors.documentClass') : undefined
        }
      />
      <TextField
        label={t('inbound.verify.reference')}
        mono
        value={reference}
        onChange={setReference}
      />
      <TextField
        label={t('inbound.verify.documentDate')}
        helperText={t('inbound.verify.documentDateHelp')}
        value={documentDate}
        onChange={setDocumentDate}
      />
      <TextField label={t('inbound.verify.amount')} mono value={amount} onChange={setAmount} />
      <TextField label={t('inbound.verify.notes')} multiline value={notes} onChange={setNotes} />
      <LinkPicker
        value={link}
        onChange={setLink}
        error={tried && !link ? t('inbound.verify.errors.link') : undefined}
      />
    </ActionDialog>
  );
}

/** Link (or, for managers, relink with a reason) a document to a party, policy or claim. */
export function LinkDialog({ doc, onClose }: DialogProps) {
  const { t } = useTranslation('work');
  const relink = Boolean(doc.objectRef);
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useLinkInbound(relink);
  const [link, setLink] = useState<LinkChoice | null>(null);
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);

  const submit = async () => {
    setTried(true);
    if (!link || (relink && reason.trim() === '')) return;
    const body = {
      id: doc.id,
      objectRef: link.ref,
      ...(relink ? { reason: reason.trim() } : {}),
    };
    try {
      await mutation.mutateAsync({ body, key: keyFor(body) });
      release();
      announce(t('inbound.link.done', { number: doc.inboundNumber }));
      onClose();
    } catch {
      // Shown in place.
    }
  };

  return (
    <ActionDialog
      title={t(relink ? 'inbound.link.relinkTitle' : 'inbound.link.title')}
      lead={t(relink ? 'inbound.link.relinkLead' : 'inbound.link.lead', {
        number: doc.inboundNumber,
        current: doc.objectRef ?? '',
      })}
      submitLabel={t(relink ? 'inbound.link.relinkSubmit' : 'inbound.link.submit')}
      failedTitle={t('inbound.link.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <LinkPicker
        value={link}
        onChange={setLink}
        error={tried && !link ? t('inbound.verify.errors.link') : undefined}
      />
      {relink ? (
        <TextField
          label={t('inbound.reason')}
          isRequired
          multiline
          maxLength={reasonMax}
          value={reason}
          onChange={setReason}
          errorMessage={tried && reason.trim() === '' ? t('inbound.errors.reason') : undefined}
        />
      ) : null}
    </ActionDialog>
  );
}

/** Reject with a reason (a rejected file is kept, never processed). */
export function RejectDialog({ doc, onClose }: DialogProps) {
  const { t } = useTranslation('work');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useRejectInbound();
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);

  const submit = async () => {
    setTried(true);
    if (reason.trim() === '') return;
    const body = { id: doc.id, reason: reason.trim() };
    try {
      await mutation.mutateAsync({ body, key: keyFor(body) });
      release();
      announce(t('inbound.reject.done', { number: doc.inboundNumber }));
      onClose();
    } catch {
      // Shown in place.
    }
  };

  return (
    <ActionDialog
      title={t('inbound.reject.title')}
      lead={t('inbound.reject.lead', { number: doc.inboundNumber })}
      submitLabel={t('inbound.reject.submit')}
      failedTitle={t('inbound.reject.failed')}
      tone="danger"
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <TextField
        label={t('inbound.reason')}
        isRequired
        multiline
        maxLength={reasonMax}
        value={reason}
        onChange={setReason}
        errorMessage={tried && reason.trim() === '' ? t('inbound.errors.reason') : undefined}
      />
    </ActionDialog>
  );
}

interface PartDraft {
  key: number;
  pageRange: string;
  documentClass: string | null;
}

/** Split into 2..20 parts by page range; the parts become child documents (the bytes are not cut yet). */
export function SplitDialog({ doc, onClose }: DialogProps) {
  const { t } = useTranslation('work');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useSplitInbound();
  const [parts, setParts] = useState<PartDraft[]>([
    { key: 1, pageRange: '', documentClass: null },
    { key: 2, pageRange: '', documentClass: null },
  ]);
  const [tried, setTried] = useState(false);
  const valid = parts.every((p) => pageRange.test(p.pageRange.trim()));

  const update = (key: number, patch: Partial<PartDraft>) => {
    setParts((list) => list.map((p) => (p.key === key ? { ...p, ...patch } : p)));
  };

  const submit = async () => {
    setTried(true);
    if (!valid) return;
    const body = {
      id: doc.id,
      parts: parts.map<SplitPart>((p) => ({
        pageRange: p.pageRange.trim(),
        ...(p.documentClass ? { documentClass: p.documentClass } : {}),
      })),
    };
    try {
      await mutation.mutateAsync({ body, key: keyFor(body) });
      release();
      announce(t('inbound.split.done', { number: doc.inboundNumber }));
      onClose();
    } catch {
      // Shown in place.
    }
  };

  return (
    <ActionDialog
      title={t('inbound.split.title')}
      lead={t('inbound.split.lead', { number: doc.inboundNumber })}
      submitLabel={t('inbound.split.submit')}
      failedTitle={t('inbound.split.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      {parts.map((p, index) => (
        <div key={p.key} className={styles.partRow}>
          <TextField
            label={t('inbound.split.pageRange', { n: index + 1 })}
            helperText={t('inbound.split.pageRangeHelp')}
            mono
            value={p.pageRange}
            onChange={(v) => {
              update(p.key, { pageRange: v });
            }}
            errorMessage={
              tried && !pageRange.test(p.pageRange.trim())
                ? t('inbound.split.errors.pageRange')
                : undefined
            }
          />
          <Select
            label={t('inbound.split.documentClass')}
            options={documentClasses.map((c) => ({ id: c, label: t(`inbound.classes.${c}`) }))}
            value={p.documentClass}
            onChange={(v) => {
              update(p.key, { documentClass: v });
            }}
          />
        </div>
      ))}
      <div className={styles.row}>
        <Button
          variant="secondary"
          size="sm"
          isDisabled={parts.length >= 20}
          onPress={() => {
            setParts((list) => [
              ...list,
              { key: Math.max(...list.map((p) => p.key)) + 1, pageRange: '', documentClass: null },
            ]);
          }}
        >
          {t('inbound.split.add')}
        </Button>
        <Button
          variant="secondary"
          size="sm"
          isDisabled={parts.length <= 2}
          onPress={() => {
            setParts((list) => list.slice(0, -1));
          }}
        >
          {t('inbound.split.remove')}
        </Button>
      </div>
    </ActionDialog>
  );
}

/** Managers: store a redacted copy next to the original, which stays on legal hold. */
export function RedactDialog({ doc, onClose }: DialogProps) {
  const { t } = useTranslation('work');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useRedactInbound();
  const [reason, setReason] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [tried, setTried] = useState(false);
  const tooBig = file !== null && file.size > maxFileBytes;

  const submit = async () => {
    setTried(true);
    if (reason.trim() === '' || !file || tooBig) return;
    const body = {
      id: doc.id,
      reason: reason.trim(),
      fileName: file.name,
      content: await readBase64(file),
    };
    try {
      await mutation.mutateAsync({ body, key: keyFor({ ...body, content: body.content.length }) });
      release();
      announce(t('inbound.redact.done', { number: doc.inboundNumber }));
      onClose();
    } catch {
      // Shown in place.
    }
  };

  return (
    <ActionDialog
      title={t('inbound.redact.title')}
      lead={t('inbound.redact.lead', { number: doc.inboundNumber })}
      submitLabel={t('inbound.redact.submit')}
      failedTitle={t('inbound.redact.failed')}
      tone="warning"
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <div className={styles.fileChoice}>
        <FileTrigger
          onSelect={(list) => {
            setFile(list?.[0] ?? null);
          }}
        >
          <Button variant="secondary">{t('inbound.redact.choose')}</Button>
        </FileTrigger>
        <span className={file ? undefined : styles.muted}>
          {file?.name ?? t('inbound.redact.noFile')}
        </span>
      </div>
      {tried && (!file || tooBig) ? (
        <p className={styles.errorText}>
          {tooBig ? t('inbound.redact.errors.size') : t('inbound.redact.errors.file')}
        </p>
      ) : null}
      <TextField
        label={t('inbound.reason')}
        isRequired
        multiline
        maxLength={reasonMax}
        value={reason}
        onChange={setReason}
        errorMessage={tried && reason.trim() === '' ? t('inbound.errors.reason') : undefined}
      />
    </ActionDialog>
  );
}
