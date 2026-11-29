import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Banner, Button, Checkbox, Select, TextField } from '../../../design-system';
import {
  actionKinds,
  complaintOutcomes,
  useProcedureText,
  type ComplaintCase,
  type ComplaintOutcome,
} from './api';
import { redressAwarded, useCaseAbilities } from './abilities';
import { CommandDialog } from './CommandDialog';
import styles from './Complaints.module.css';

export type ComplaintAction =
  | 'classify'
  | 'link'
  | 'acknowledge'
  | 'addAction'
  | 'submitReply'
  | 'approveReply'
  | 'escalate'
  | 'close';

const trimmed = (v: string): string | undefined => (v.trim() === '' ? undefined : v.trim());
const opt = (key: string, v: string): Record<string, string> => {
  const value = trimmed(v);
  return value ? { [key]: value } : {};
};

/** The decision bar of a case: the buttons that apply, each opening its command dialog. */
export function ComplaintActions({ data }: { data: ComplaintCase }) {
  const { t } = useTranslation('compliance');
  const [open, setOpen] = useState<ComplaintAction | null>(null);
  const can = useCaseAbilities(data);
  const c = data.complaint ?? {};
  const base = {
    id: c.complaintId ?? '',
    number: c.number ?? data.number ?? '',
    onClose: () => {
      setOpen(null);
    },
  };

  const button = (
    action: ComplaintAction,
    enabled: boolean,
    variant: 'primary' | 'secondary' | 'commit' | 'ghost' = 'secondary',
  ) =>
    enabled ? (
      <Button
        key={action}
        variant={variant}
        onPress={() => {
          setOpen(action);
        }}
      >
        {t(`complaints.actions.${action}.button`)}
      </Button>
    ) : null;

  const buttons = [
    button('acknowledge', can.acknowledge, 'primary'),
    button('addAction', can.addAction),
    button('submitReply', can.submitReply, 'primary'),
    button('approveReply', can.approveReply, 'primary'),
    button('escalate', can.escalate),
    button('close', can.close, 'commit'),
    button('classify', can.classify, 'ghost'),
    button('link', can.link, 'ghost'),
  ].filter(Boolean);

  return (
    <div className={styles.stack}>
      {can.pending && can.ownReply ? (
        <Banner variant="warning" live="none" title={t('complaints.sod.title')}>
          {t('complaints.sod.body')}
        </Banner>
      ) : null}
      {buttons.length > 0 ? (
        <div className={styles.actions}>{buttons}</div>
      ) : (
        <p className="ds-caption">{t('complaints.actions.none')}</p>
      )}
      {open === 'classify' ? <ClassifyDialog {...base} data={data} /> : null}
      {open === 'link' ? <LinkDialog {...base} /> : null}
      {open === 'acknowledge' ? <AcknowledgeDialog {...base} /> : null}
      {open === 'addAction' ? <AddActionDialog {...base} /> : null}
      {open === 'submitReply' ? <SubmitReplyDialog {...base} data={data} /> : null}
      {open === 'approveReply' ? <ApproveReplyDialog {...base} data={data} /> : null}
      {open === 'escalate' ? <EscalateDialog {...base} /> : null}
      {open === 'close' ? <CloseDialog {...base} data={data} /> : null}
    </div>
  );
}

interface DialogProps {
  id: string;
  number: string;
  onClose: () => void;
}

function useCopy(action: ComplaintAction, number: string) {
  const { t } = useTranslation('compliance');
  return {
    t,
    title: t(`complaints.actions.${action}.title`),
    lead: t(`complaints.actions.${action}.lead`, { number }),
    submitLabel: t(`complaints.actions.${action}.submit`),
    doneLabel: t(`complaints.actions.${action}.done`, { number }),
  };
}

function AcknowledgeDialog({ id, number, onClose }: DialogProps) {
  const copy = useCopy('acknowledge', number);
  const [note, setNote] = useState('');
  return (
    <CommandDialog
      name="acknowledge"
      {...copy}
      number={number}
      onClose={onClose}
      buildBody={() => ({ id, ...opt('note', note) })}
    >
      <TextField
        label={copy.t('complaints.actions.note')}
        helperText={copy.t('complaints.actions.noteHelp')}
        multiline
        minRows={2}
        value={note}
        onChange={setNote}
      />
    </CommandDialog>
  );
}

function ClassifyDialog({ id, number, onClose, data }: DialogProps & { data: ComplaintCase }) {
  const copy = useCopy('classify', number);
  const c = data.complaint ?? {};
  const [category, setCategory] = useState(c.category ?? '');
  const [cause, setCause] = useState(c.cause ?? '');
  const [productLine, setProductLine] = useState(c.productLine ?? '');
  const [vulnerable, setVulnerable] = useState(c.vulnerable ?? false);
  const [tried, setTried] = useState(false);
  return (
    <CommandDialog
      name="classify"
      {...copy}
      number={number}
      onClose={onClose}
      onInvalid={() => {
        setTried(true);
      }}
      buildBody={() =>
        trimmed(category)
          ? {
              id,
              category: category.trim().toUpperCase().replace(/\s+/g, '_'),
              vulnerable,
              ...opt('cause', cause),
              ...opt('productLine', productLine),
            }
          : null
      }
    >
      <TextField
        label={copy.t('complaints.actions.category')}
        helperText={copy.t('complaints.actions.categoryHelp')}
        isRequired
        value={category}
        onChange={setCategory}
        errorMessage={
          tried && !trimmed(category) ? copy.t('complaints.actions.required') : undefined
        }
      />
      <TextField label={copy.t('complaints.actions.cause')} value={cause} onChange={setCause} />
      <TextField
        label={copy.t('complaints.actions.productLine')}
        value={productLine}
        onChange={setProductLine}
      />
      <Checkbox isSelected={vulnerable} onChange={setVulnerable}>
        {copy.t('complaints.actions.vulnerable')}
      </Checkbox>
    </CommandDialog>
  );
}

const linkModules = ['POL', 'CLM', 'PTY'] as const;
type LinkModule = (typeof linkModules)[number];
const linkTypes: Record<LinkModule, string> = {
  POL: 'POLICY',
  CLM: 'CLAIM',
  PTY: 'PARTY',
};

function LinkDialog({ id, number, onClose }: DialogProps) {
  const copy = useCopy('link', number);
  const [module, setModule] = useState<LinkModule>('POL');
  const [objectId, setObjectId] = useState('');
  const [tried, setTried] = useState(false);
  return (
    <CommandDialog
      name="link"
      {...copy}
      number={number}
      onClose={onClose}
      onInvalid={() => {
        setTried(true);
      }}
      buildBody={() =>
        trimmed(objectId)
          ? { id, links: [{ module, type: linkTypes[module], id: objectId.trim() }] }
          : null
      }
    >
      <Select
        label={copy.t('complaints.actions.linkKind')}
        options={linkModules.map((m) => ({
          id: m,
          label: copy.t(`complaints.link.${linkTypes[m]}`),
        }))}
        value={module}
        onChange={(v) => {
          if (v) setModule(v as LinkModule);
        }}
      />
      <TextField
        label={copy.t('complaints.actions.objectId')}
        isRequired
        value={objectId}
        onChange={setObjectId}
        errorMessage={
          tried && !trimmed(objectId) ? copy.t('complaints.actions.required') : undefined
        }
      />
    </CommandDialog>
  );
}

function AddActionDialog({ id, number, onClose }: DialogProps) {
  const copy = useCopy('addAction', number);
  const [kind, setKind] = useState<string>(actionKinds[0]);
  const [note, setNote] = useState('');
  return (
    <CommandDialog
      name="add-action"
      {...copy}
      number={number}
      onClose={onClose}
      buildBody={() => ({ id, kind, ...opt('note', note) })}
    >
      <Select
        label={copy.t('complaints.actions.kind')}
        options={actionKinds.map((k) => ({ id: k, label: copy.t(`complaints.stepKind.${k}`) }))}
        value={kind}
        onChange={(v) => {
          if (v) setKind(v);
        }}
      />
      <TextField
        label={copy.t('complaints.actions.note')}
        helperText={copy.t('complaints.actions.noteHelp')}
        multiline
        minRows={3}
        value={note}
        onChange={setNote}
      />
    </CommandDialog>
  );
}

function SubmitReplyDialog({ id, number, onClose, data }: DialogProps & { data: ComplaintCase }) {
  const copy = useCopy('submitReply', number);
  const c = data.complaint ?? {};
  const [outcome, setOutcome] = useState<ComplaintOutcome | null>(null);
  const [text, setText] = useState(c.replyText ?? '');
  const [redress, setRedress] = useState(c.redressAmount ?? '');
  const [rootCause, setRootCause] = useState(c.rootCause ?? '');
  const [tried, setTried] = useState(false);
  const language = c.language ?? 'el';
  const [showProcedure, setShowProcedure] = useState(false);
  const procedure = useProcedureText(language, showProcedure);
  const amountBad = redress.trim() !== '' && !/^\d+(\.\d{1,2})?$/.test(redress.trim());
  return (
    <CommandDialog
      name="submit-reply"
      {...copy}
      number={number}
      onClose={onClose}
      onInvalid={() => {
        setTried(true);
      }}
      buildBody={() =>
        outcome && trimmed(text) && !amountBad
          ? {
              id,
              outcome,
              replyText: text.trim(),
              ...opt('redressAmount', redress),
              ...opt('rootCause', rootCause),
            }
          : null
      }
    >
      <Select
        label={copy.t('complaints.actions.outcome')}
        isRequired
        options={complaintOutcomes.map((o) => ({
          id: o,
          label: copy.t(`complaints.outcome.${o}`),
        }))}
        value={outcome}
        onChange={(v) => {
          setOutcome(v as ComplaintOutcome | null);
        }}
        errorMessage={tried && !outcome ? copy.t('complaints.actions.required') : undefined}
      />
      <TextField
        label={copy.t('complaints.actions.replyText')}
        multiline
        minRows={5}
        isRequired
        value={text}
        onChange={setText}
        errorMessage={tried && !trimmed(text) ? copy.t('complaints.actions.required') : undefined}
      />
      <div className={styles.procedure}>
        <Button
          variant="ghost"
          size="sm"
          onPress={() => {
            setShowProcedure((v) => !v);
          }}
        >
          {copy.t(showProcedure ? 'complaints.procedure.hide' : 'complaints.procedure.show')}
        </Button>
        {showProcedure ? (
          procedure.isPending ? (
            <p className="ds-caption">{copy.t('complaints.procedure.loading')}</p>
          ) : procedure.isError ? (
            <p className="ds-caption">{copy.t('complaints.procedure.failed')}</p>
          ) : (
            <div className={styles.procedureText} tabIndex={0}>
              <p className="ds-caption">
                {copy.t('complaints.procedure.version', { version: procedure.data.version ?? '—' })}
              </p>
              <p>{procedure.data.text}</p>
            </div>
          )
        ) : null}
      </div>
      <TextField
        label={copy.t('complaints.actions.redress')}
        helperText={copy.t('complaints.actions.redressHelp')}
        inputMode="decimal"
        value={redress}
        onChange={setRedress}
        errorMessage={tried && amountBad ? copy.t('complaints.actions.amountInvalid') : undefined}
      />
      <TextField
        label={copy.t('complaints.actions.rootCause')}
        helperText={copy.t('complaints.actions.rootCauseHelp')}
        value={rootCause}
        onChange={setRootCause}
      />
      <Banner variant="info" live="none" title={copy.t('complaints.approvalRule.title')}>
        {copy.t('complaints.approvalRule.body')}
      </Banner>
    </CommandDialog>
  );
}

function ApproveReplyDialog({ id, number, onClose, data }: DialogProps & { data: ComplaintCase }) {
  const copy = useCopy('approveReply', number);
  const c = data.complaint ?? {};
  const [decision, setDecision] = useState<'approve' | 'return'>('approve');
  const [comment, setComment] = useState('');
  const outcomeKey = (c.outcome ?? '').toUpperCase();
  return (
    <CommandDialog
      name="approve-reply"
      {...copy}
      number={number}
      onClose={onClose}
      submitLabel={copy.t(
        decision === 'approve'
          ? 'complaints.actions.approveReply.submit'
          : 'complaints.actions.approveReply.submitReturn',
      )}
      buildBody={() => ({ id, approved: decision === 'approve', ...opt('comment', comment) })}
    >
      <dl className={styles.facts}>
        <dt>{copy.t('complaints.reply.outcome')}</dt>
        <dd>
          {outcomeKey
            ? copy.t(`complaints.outcome.${outcomeKey}`, { defaultValue: c.outcome })
            : '—'}
        </dd>
        <dt>{copy.t('complaints.reply.redress')}</dt>
        <dd>{c.redressAmount ?? '—'}</dd>
        <dt>{copy.t('complaints.reply.author')}</dt>
        <dd>{c.replyAuthor ?? '—'}</dd>
      </dl>
      <blockquote className={styles.replyText}>{c.replyText}</blockquote>
      <Select
        label={copy.t('complaints.actions.decision')}
        options={[
          { id: 'approve', label: copy.t('complaints.actions.decisionApprove') },
          { id: 'return', label: copy.t('complaints.actions.decisionReturn') },
        ]}
        value={decision}
        onChange={(v) => {
          if (v) setDecision(v as 'approve' | 'return');
        }}
      />
      <TextField
        label={copy.t('complaints.actions.comment')}
        multiline
        minRows={2}
        value={comment}
        onChange={setComment}
      />
    </CommandDialog>
  );
}

function EscalateDialog({ id, number, onClose }: DialogProps) {
  const copy = useCopy('escalate', number);
  const [body, setBody] = useState('');
  const [reference, setReference] = useState('');
  return (
    <CommandDialog
      name="escalate"
      {...copy}
      number={number}
      onClose={onClose}
      buildBody={() => ({ id, ...opt('adrBody', body), ...opt('reference', reference) })}
    >
      <TextField label={copy.t('complaints.actions.adrBody')} value={body} onChange={setBody} />
      <TextField
        label={copy.t('complaints.actions.adrReference')}
        value={reference}
        onChange={setReference}
      />
    </CommandDialog>
  );
}

function CloseDialog({ id, number, onClose, data }: DialogProps & { data: ComplaintCase }) {
  const copy = useCopy('close', number);
  const c = data.complaint ?? {};
  const awarded = redressAwarded(c.redressAmount);
  const [reason, setReason] = useState('');
  const [rootCause, setRootCause] = useState(c.rootCause ?? '');
  const [paymentRef, setPaymentRef] = useState('');
  const [redressReason, setRedressReason] = useState('');
  const [tried, setTried] = useState(false);
  const upheld = (c.outcome ?? '').toUpperCase().includes('UPHELD');
  const redressMissing = awarded && !trimmed(paymentRef) && !trimmed(redressReason);
  const rootMissing = upheld && !trimmed(rootCause);
  return (
    <CommandDialog
      name="close"
      {...copy}
      number={number}
      tone="warning"
      onClose={onClose}
      onInvalid={() => {
        setTried(true);
      }}
      buildBody={() =>
        redressMissing || rootMissing
          ? null
          : {
              id,
              ...opt('reason', reason),
              ...opt('rootCause', rootCause),
              ...opt('redressPaymentRef', paymentRef),
              ...opt('redressReason', redressReason),
            }
      }
    >
      <TextField
        label={copy.t('complaints.actions.closeReason')}
        multiline
        minRows={2}
        value={reason}
        onChange={setReason}
      />
      {upheld ? (
        <TextField
          label={copy.t('complaints.actions.rootCause')}
          isRequired
          value={rootCause}
          onChange={setRootCause}
          errorMessage={tried && rootMissing ? copy.t('complaints.actions.required') : undefined}
        />
      ) : null}
      {awarded ? (
        <>
          <Banner variant="info" live="none" title={copy.t('complaints.redress.title')}>
            {copy.t('complaints.redress.body', { amount: c.redressAmount ?? '' })}
          </Banner>
          <TextField
            label={copy.t('complaints.actions.paymentRef')}
            value={paymentRef}
            onChange={setPaymentRef}
          />
          <TextField
            label={copy.t('complaints.actions.redressReason')}
            helperText={copy.t('complaints.actions.redressReasonHelp')}
            value={redressReason}
            onChange={setRedressReason}
            errorMessage={
              tried && redressMissing ? copy.t('complaints.redress.required') : undefined
            }
          />
        </>
      ) : null}
    </CommandDialog>
  );
}
