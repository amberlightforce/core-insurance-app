import { CalendarDateTime, getLocalTimeZone, now } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { DateTimePicker, Select, TextField, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import {
  useScheduleMatrix,
  useSubmitMatrix,
  useUpdateEntry,
  type EntryChange,
  type MatrixEntry,
  type MatrixOutcome,
  type ScenarioInput,
} from './api';
import {
  actorTypes,
  channelCodes,
  emptyScenario,
  isAmount,
  outcomes,
  toScenarioInput,
  transactionTypes,
  wildcard,
  type ScenarioForm,
} from './model';
import { useDim } from './useDim';

/** Add or edit one entry of a DRAFT. The key dimensions are fixed while editing: a different key is a new entry. */
export function EntryDialog(props: { matrixId: string; entry?: MatrixEntry; onClose: () => void }) {
  const { t } = useTranslation('channels');
  const dim = useDim();
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useUpdateEntry();
  const editing = props.entry !== undefined;
  const [transaction, setTransaction] = useState(props.entry?.transactionType ?? '');
  const [channel, setChannel] = useState(props.entry?.channel ?? wildcard);
  const [actor, setActor] = useState(props.entry?.actorType ?? wildcard);
  const [product, setProduct] = useState(
    props.entry && props.entry.productLine !== wildcard ? props.entry.productLine : '',
  );
  const [outcome, setOutcome] = useState<MatrixOutcome | ''>(props.entry?.outcome ?? '');
  const [max, setMax] = useState(props.entry?.maxAmount ?? '');
  const [tried, setTried] = useState(false);
  const maxInvalid = max.trim() !== '' && !isAmount(max);
  const transactionOptions = [wildcard, ...transactionTypes].map((id) => ({
    id,
    label: id === wildcard ? t('matrix.any') : id,
  }));
  return (
    <ActionDialog
      title={t(editing ? 'matrix.entry.editTitle' : 'matrix.entry.addTitle')}
      lead={t('matrix.entry.lead')}
      submitLabel={t('matrix.entry.save')}
      failedTitle={t('matrix.entry.failed')}
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        setTried(true);
        if (transaction === '' || outcome === '' || maxInvalid) return;
        const change: EntryChange = {
          transactionType: transaction,
          channel,
          actorType: actor,
          productLine: product.trim() === '' ? wildcard : product.trim(),
          outcome,
          maxAmount: outcome === 'ALLOW' && max.trim() !== '' ? max.trim() : null,
        };
        const body = { matrixId: props.matrixId, entries: [change] };
        mutation.mutate(
          { body, key: keyFor(body) },
          {
            onSuccess: () => {
              release();
              announce(t('matrix.entry.saved'));
              props.onClose();
            },
          },
        );
      }}
    >
      <Select
        label={t('matrix.col.transaction')}
        value={transaction === '' ? null : transaction}
        onChange={(v) => {
          setTransaction(v ?? '');
        }}
        isDisabled={editing}
        options={transactionOptions}
        errorMessage={tried && transaction === '' ? t('matrix.entry.required') : undefined}
      />
      <Select
        label={t('matrix.col.channel')}
        value={channel}
        onChange={(v) => {
          setChannel(v ?? wildcard);
        }}
        isDisabled={editing}
        options={[wildcard, ...channelCodes].map((id) => ({ id, label: dim('channel', id) }))}
      />
      <Select
        label={t('matrix.col.actor')}
        value={actor}
        onChange={(v) => {
          setActor(v ?? wildcard);
        }}
        isDisabled={editing}
        options={[wildcard, ...actorTypes].map((id) => ({ id, label: dim('actor', id) }))}
      />
      <TextField
        label={t('matrix.col.product')}
        helperText={t('matrix.entry.productHelp')}
        value={product}
        onChange={setProduct}
        isDisabled={editing}
        maxLength={40}
      />
      <Select
        label={t('matrix.col.outcome')}
        value={outcome === '' ? null : outcome}
        onChange={(v) => {
          setOutcome(outcomes.find((o) => o === v) ?? '');
        }}
        options={outcomes.map((id) => ({
          id,
          label: t(`matrix.outcome.${id}`),
          description: t(`matrix.outcome.${id}Help`),
        }))}
        errorMessage={tried && outcome === '' ? t('matrix.entry.required') : undefined}
      />
      {outcome === 'ALLOW' ? (
        <TextField
          label={t('matrix.col.max')}
          helperText={t('matrix.entry.maxHelp')}
          value={max}
          onChange={setMax}
          inputMode="decimal"
          errorMessage={maxInvalid ? t('matrix.entry.maxInvalid') : undefined}
        />
      ) : null}
    </ActionDialog>
  );
}

/** Remove an entry of a DRAFT (the server refuses a final one). */
export function RemoveDialog(props: { matrixId: string; entry: MatrixEntry; onClose: () => void }) {
  const { t } = useTranslation('channels');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useUpdateEntry();
  const { entry } = props;
  return (
    <ActionDialog
      title={t('matrix.remove.title')}
      lead={t('matrix.remove.lead', {
        transaction: entry.transactionType,
        channel: entry.channel,
        actor: entry.actorType,
        product: entry.productLine,
      })}
      submitLabel={t('matrix.remove.submit')}
      failedTitle={t('matrix.remove.failed')}
      tone="danger"
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        const body = {
          matrixId: props.matrixId,
          entries: [
            {
              transactionType: entry.transactionType,
              channel: entry.channel,
              actorType: entry.actorType,
              productLine: entry.productLine,
              remove: true,
            },
          ],
        };
        mutation.mutate(
          { body, key: keyFor(body) },
          {
            onSuccess: () => {
              release();
              announce(t('matrix.remove.done'));
              props.onClose();
            },
          },
        );
      }}
    />
  );
}

/** One what-if scenario: who asks for what, and the outcome expected. Kept in the browser until it is run or saved. */
export function ScenarioDialog(props: {
  onClose: () => void;
  onAdd: (scenario: ScenarioInput) => void;
}) {
  const { t } = useTranslation('channels');
  const dim = useDim();
  const [form, setForm] = useState<ScenarioForm>(emptyScenario);
  const [tried, setTried] = useState(false);
  const set = <K extends keyof ScenarioForm>(key: K, value: ScenarioForm[K]) => {
    setForm((f) => ({ ...f, [key]: value }));
  };
  const amountInvalid = form.amount.trim() !== '' && !isAmount(form.amount);
  const required = (v: string) => (tried && v === '' ? t('matrix.entry.required') : undefined);
  return (
    <ActionDialog
      title={t('matrix.scenario.addTitle')}
      lead={t('matrix.scenario.lead')}
      submitLabel={t('matrix.scenario.add')}
      failedTitle={t('matrix.scenario.failed')}
      isBusy={false}
      error={null}
      onClose={props.onClose}
      onSubmit={() => {
        setTried(true);
        const expect = outcomes.find((o) => o === form.expect);
        if (
          form.name.trim() === '' ||
          form.transactionType === '' ||
          form.channel === '' ||
          form.actorType === '' ||
          !expect ||
          amountInvalid
        ) {
          return;
        }
        props.onAdd(toScenarioInput(form, expect));
        props.onClose();
      }}
    >
      <TextField
        label={t('matrix.scenario.name')}
        value={form.name}
        onChange={(v) => {
          set('name', v);
        }}
        maxLength={80}
        errorMessage={required(form.name.trim())}
      />
      <Select
        label={t('matrix.col.transaction')}
        value={form.transactionType === '' ? null : form.transactionType}
        onChange={(v) => {
          set('transactionType', v ?? '');
        }}
        options={transactionTypes.map((id) => ({ id, label: id }))}
        errorMessage={required(form.transactionType)}
      />
      <Select
        label={t('matrix.col.channel')}
        value={form.channel === '' ? null : form.channel}
        onChange={(v) => {
          set('channel', v ?? '');
        }}
        options={channelCodes.map((id) => ({ id, label: dim('channel', id) }))}
        errorMessage={required(form.channel)}
      />
      <Select
        label={t('matrix.col.actor')}
        value={form.actorType === '' ? null : form.actorType}
        onChange={(v) => {
          set('actorType', v ?? '');
        }}
        options={actorTypes.map((id) => ({ id, label: dim('actor', id) }))}
        errorMessage={required(form.actorType)}
      />
      <TextField
        label={t('matrix.col.product')}
        value={form.productLine}
        onChange={(v) => {
          set('productLine', v);
        }}
        maxLength={40}
      />
      <TextField
        label={t('matrix.scenario.amount')}
        helperText={t('matrix.scenario.amountHelp')}
        value={form.amount}
        onChange={(v) => {
          set('amount', v);
        }}
        inputMode="decimal"
        errorMessage={amountInvalid ? t('matrix.entry.maxInvalid') : undefined}
      />
      <Select
        label={t('matrix.scenario.expect')}
        value={form.expect === '' ? null : form.expect}
        onChange={(v) => {
          set('expect', outcomes.find((o) => o === v) ?? '');
        }}
        options={outcomes.map((id) => ({ id, label: t(`matrix.outcome.${id}`) }))}
        errorMessage={required(form.expect)}
      />
    </ActionDialog>
  );
}

/** The maker sends a DRAFT for approval. A second person, never the maker, must then schedule it. */
export function SubmitDialog(props: { matrixId: string; changes: number; onClose: () => void }) {
  const { t } = useTranslation('channels');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useSubmitMatrix();
  return (
    <ActionDialog
      title={t('matrix.submit.title')}
      lead={t('matrix.submit.lead', { count: props.changes })}
      submitLabel={t('matrix.submit.submit')}
      failedTitle={t('matrix.submit.failed')}
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        const body = { matrixId: props.matrixId };
        mutation.mutate(
          { body, key: keyFor(body) },
          {
            onSuccess: () => {
              release();
              announce(t('matrix.submit.done'));
              props.onClose();
            },
          },
        );
      }}
    >
      <p className="ds-caption">{t('matrix.submit.sod')}</p>
    </ActionDialog>
  );
}

/** The checker activates a SUBMITTED matrix, now or from a later instant. */
export function ScheduleDialog(props: { matrixId: string; changes: number; onClose: () => void }) {
  const { t } = useTranslation('channels');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useScheduleMatrix();
  const zone = getLocalTimeZone();
  const [from, setFrom] = useState<CalendarDateTime | null>(null);
  // Read once when the dialog opens: the check must not drift while the user types.
  const [openedAt] = useState(() => Date.now());
  const [earliest] = useState(nowLocal);
  const past = from !== null && from.toDate(zone).getTime() < openedAt - 60_000;
  return (
    <ActionDialog
      title={t('matrix.schedule.title')}
      lead={t('matrix.schedule.lead', { count: props.changes })}
      submitLabel={t('matrix.schedule.submit')}
      failedTitle={t('matrix.schedule.failed')}
      tone="warning"
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={props.onClose}
      onSubmit={() => {
        if (past) return;
        const body = {
          matrixId: props.matrixId,
          ...(from ? { effectiveFrom: from.toDate(zone).toISOString() } : {}),
        };
        mutation.mutate(
          { body, key: keyFor(body) },
          {
            onSuccess: () => {
              release();
              announce(t('matrix.schedule.done'));
              props.onClose();
            },
          },
        );
      }}
    >
      <DateTimePicker
        label={t('matrix.schedule.from')}
        description={t('matrix.schedule.fromHelp')}
        value={from}
        onChange={setFrom}
        minValue={earliest}
        {...(past ? { errorMessage: t('matrix.schedule.past') } : {})}
      />
    </ActionDialog>
  );
}

function nowLocal(): CalendarDateTime {
  const n = now(getLocalTimeZone());
  return new CalendarDateTime(n.year, n.month, n.day, n.hour, n.minute);
}
