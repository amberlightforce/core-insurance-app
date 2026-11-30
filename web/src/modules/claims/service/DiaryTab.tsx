import { parseDate } from '@internationalized/date';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import type { ClaimView } from '../../../api/types';
import {
  Button,
  DatePicker,
  EmptyState,
  StatusPill,
  TextField,
  announce,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { ActionDialog } from '../ActionDialog';
import { athensToday } from '../../quote/time';
import { useCompleteDiary, useCreateDiary, useDiary, type DiaryEntryView } from './api';

function DiaryDialog({ claimId, onClose }: { claimId: string; onClose: () => void }) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useCreateDiary(claimId);
  const [title, setTitle] = useState('');
  const [due, setDue] = useState('');
  const [assignee, setAssignee] = useState('');
  const [note, setNote] = useState('');
  const [tried, setTried] = useState(false);
  const submit = async () => {
    setTried(true);
    if (!title.trim() || !due) return;
    const request = {
      claimId,
      dueDate: due,
      title: title.trim(),
      ...(assignee.trim() ? { assignee: assignee.trim() } : {}),
      ...(note.trim() ? { note: note.trim() } : {}),
    };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('diary.created'));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };
  return (
    <ActionDialog
      title={t('diary.create.title')}
      lead={t('diary.create.lead')}
      submitLabel={t('diary.create.submit')}
      failedTitle={t('diary.create.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <div className={styles.grid}>
        <TextField
          label={t('diary.create.name')}
          isRequired
          maxLength={200}
          value={title}
          onChange={setTitle}
          {...(tried && !title.trim() ? { errorMessage: t('diary.create.errors.title') } : {})}
        />
        <DatePicker
          label={t('diary.create.due')}
          isRequired
          value={due ? parseDate(due) : null}
          onChange={(v) => {
            setDue(v ? v.toString() : '');
          }}
          {...(tried && !due ? { errorMessage: t('diary.create.errors.due') } : {})}
        />
        <TextField label={t('diary.create.assignee')} value={assignee} onChange={setAssignee} />
      </div>
      <TextField
        label={t('diary.create.note')}
        multiline
        maxLength={2000}
        value={note}
        onChange={setNote}
      />
    </ActionDialog>
  );
}

/** Diary of the claim file: follow-ups by due date; overdue open entries are flagged, completing is one press. */
export function DiaryPanel({ claim }: { claim: ClaimView }) {
  const { t } = useTranslation('claims');
  const fmt = useFormat();
  const claimId = claim.summary.claimId;
  const query = useDiary(claimId);
  const complete = useCompleteDiary(claimId);
  const { keyFor, release } = useIdempotencyKey();
  const [creating, setCreating] = useState(false);
  const today = athensToday();

  const columns = useMemo<DataColumn<DiaryEntryView>[]>(
    () => [
      textColumn<DiaryEntryView>('due', t('diary.columns.due'), (e) => fmt.date(e.dueDate), {
        size: 120,
      }),
      textColumn<DiaryEntryView>(
        'title',
        t('diary.columns.title'),
        (e) => (e.note ? `${e.title} — ${e.note}` : e.title),
        { size: 380 },
      ),
      textColumn<DiaryEntryView>('assignee', t('diary.columns.assignee'), (e) => e.assignee ?? '—'),
      statusColumn<DiaryEntryView>(
        'status',
        t('diary.columns.status'),
        (e) => e.status,
        (e) =>
          e.status === 'DONE' ? (
            <StatusPill semantic="success" text={t('diary.statuses.DONE')} />
          ) : e.dueDate < today ? (
            <StatusPill semantic="overdue" text={t('diary.overdue')} />
          ) : (
            <StatusPill semantic="info" text={t('diary.statuses.OPEN')} />
          ),
      ),
      {
        id: 'actions',
        header: t('diary.columns.actions'),
        enableSorting: false,
        meta: { label: t('diary.columns.actions') },
        cell: ({ row }) =>
          row.original.status === 'OPEN' ? (
            <Button
              size="sm"
              variant="secondary"
              isDisabled={complete.isPending}
              onPress={() => {
                const request = { diaryId: row.original.diaryId };
                complete.mutate(
                  { request, key: keyFor(request) },
                  {
                    onSuccess: () => {
                      release();
                      announce(t('diary.completed'));
                    },
                  },
                );
              }}
            >
              {t('diary.complete')}
            </Button>
          ) : null,
      },
    ],
    [t, fmt, today, complete, keyFor, release],
  );

  return (
    <Section
      title={t('diary.title')}
      meta={t('diary.meta')}
      actions={
        <Button
          size="sm"
          onPress={() => {
            setCreating(true);
          }}
        >
          {t('diary.create.action')}
        </Button>
      }
    >
      <QueryView query={query}>
        {(data) => (
          <SimpleTable<DiaryEntryView>
            aria-label={t('diary.title')}
            columns={columns}
            data={data.items ?? []}
            getRowId={(e) => e.diaryId}
            emptyState={
              <EmptyState
                kind="first-use"
                headingLevel={3}
                illustration={<></>}
                headline={t('diary.emptyTitle')}
                description={t('diary.emptyBody')}
              />
            }
          />
        )}
      </QueryView>
      {complete.isError ? <p role="alert">{t('diary.completeFailed')}</p> : null}
      {creating ? (
        <DiaryDialog
          claimId={claimId}
          onClose={() => {
            setCreating(false);
          }}
        />
      ) : null}
    </Section>
  );
}
