import { Download, History, Pencil, Trash2 } from 'lucide-react';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { noteExportRoles, noteRoles } from '../../../auth/roles';
import { useDevSession } from '../../../dev-auth/devAuth';
import {
  Banner,
  Button,
  Popover,
  SearchField,
  Select,
  StatusPill,
  TextField,
  announce,
  type SelectOption,
} from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import { Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import { useFormat } from '../../staff/useFormat';
import {
  noteVisibilities,
  useCreateNote,
  useDeleteNote,
  useEditNote,
  useExportNotes,
  useNoteHistory,
  useNotes,
  type Note,
  type NoteVisibility,
} from './api';
import styles from './Notes.module.css';

const maxBody = 4000;

export interface NotesPanelProps {
  /** Module code of the subject, upper case (POL, CLM, PTY, WRK, ...). */
  subjectModule: string;
  /** Subject type as the API knows it (Policy, Claim, Party, Activity, ...). */
  subjectType: string;
  /** Business id of the subject. */
  subjectId: string;
  /** Section title; defaults to «Notes». */
  title?: string;
}

const visibilityPill = {
  STAFF: 'info',
  MANAGERS: 'warning',
  PRIVATE: 'read-only',
} as const;

/** «dev:claims» becomes «claims»: the note carries the author's actor id, not a display name yet. */
const authorOf = (actor: string) => actor.slice(actor.lastIndexOf(':') + 1);

function VisibilityPill({ visibility }: { visibility: NoteVisibility }) {
  const { t } = useTranslation('work');
  return (
    <StatusPill
      semantic={visibilityPill[visibility]}
      text={t(`notes.visibility.${visibility}`)}
      size="sm"
      announceChanges={false}
    />
  );
}

function useVisibilityOptions(): SelectOption[] {
  const { t } = useTranslation('work');
  return noteVisibilities.map((v) => ({
    id: v,
    label: t(`notes.visibility.${v}`),
    description: t(`notes.visibilityHelp.${v}`),
  }));
}

function HistoryPopover({ note }: { note: Note }) {
  const { t } = useTranslation('work');
  const fmt = useFormat();
  const [open, setOpen] = useState(false);
  const history = useNoteHistory(note.id, open);
  return (
    <Popover
      title={t('notes.history.title')}
      size="md"
      isOpen={open}
      onOpenChange={setOpen}
      status={history.isPending ? 'loading' : history.isError ? 'error' : 'ready'}
      onRetry={() => void history.refetch()}
      trigger={
        <Button variant="link" size="sm" icon={History}>
          {t('notes.edited', { version: note.version })}
        </Button>
      }
    >
      <ol className={styles.versions}>
        {[...(history.data ?? [])].reverse().map((v) => (
          <li key={v.version} className={styles.version}>
            <div className={styles.versionHead}>
              <strong>{t('notes.history.version', { version: v.version })}</strong>
              <span className={styles.meta}>
                {authorOf(v.editedBy)} · {fmt.dateTime(v.editedAt)}
              </span>
              <VisibilityPill visibility={v.visibility} />
            </div>
            <p className={styles.body}>{v.body}</p>
          </li>
        ))}
      </ol>
    </Popover>
  );
}

function EditDialog({
  note,
  objectRef,
  onClose,
}: {
  note: Note;
  objectRef: string;
  onClose: () => void;
}) {
  const { t } = useTranslation('work');
  const { keyFor, release } = useIdempotencyKey();
  const options = useVisibilityOptions();
  const edit = useEditNote(objectRef);
  const [body, setBody] = useState(note.body);
  const [visibility, setVisibility] = useState<string>(note.visibility);
  const [tried, setTried] = useState(false);

  const submit = async () => {
    setTried(true);
    if (!body.trim()) return;
    const request = {
      id: note.id,
      body: body.trim(),
      visibility,
      recordVersion: note.recordVersion,
    };
    try {
      await edit.mutateAsync({ body: request, key: keyFor(request) });
      release();
      announce(t('notes.edit.done'));
      onClose();
    } catch {
      // Shown in the dialog (a stale copy or a closed window); the text is kept.
    }
  };

  return (
    <ActionDialog
      title={t('notes.edit.title')}
      lead={t('notes.edit.lead')}
      submitLabel={t('notes.edit.submit')}
      failedTitle={t('notes.edit.failed')}
      isBusy={edit.isPending}
      error={edit.isError ? edit.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <TextField
        label={t('notes.fields.body')}
        multiline
        minRows={4}
        maxLength={maxBody}
        value={body}
        onChange={setBody}
        isRequired
        errorMessage={tried && !body.trim() ? t('notes.fields.bodyRequired') : undefined}
      />
      <Select
        label={t('notes.fields.visibility')}
        options={options}
        value={visibility}
        onChange={(v) => {
          if (v) setVisibility(v);
        }}
      />
    </ActionDialog>
  );
}

function DeleteDialog({
  note,
  mine,
  objectRef,
  onClose,
}: {
  note: Note;
  mine: boolean;
  objectRef: string;
  onClose: () => void;
}) {
  const { t } = useTranslation('work');
  const { keyFor, release } = useIdempotencyKey();
  const remove = useDeleteNote(objectRef);
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);

  const submit = async () => {
    setTried(true);
    if (!mine && !reason.trim()) return;
    const request = { id: note.id, ...(reason.trim() ? { reason: reason.trim() } : {}) };
    try {
      await remove.mutateAsync({ body: request, key: keyFor(request) });
      release();
      announce(t('notes.delete.done'));
      onClose();
    } catch {
      // Shown in the dialog; the reason is kept for the retry.
    }
  };

  return (
    <ActionDialog
      title={t('notes.delete.title')}
      lead={mine ? t('notes.delete.leadOwn') : t('notes.delete.leadOther')}
      submitLabel={t('notes.delete.submit')}
      failedTitle={t('notes.delete.failed')}
      tone="danger"
      isBusy={remove.isPending}
      error={remove.isError ? remove.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <blockquote className={styles.quote}>{note.body}</blockquote>
      <TextField
        label={t('notes.fields.reason')}
        multiline
        minRows={2}
        maxLength={500}
        value={reason}
        onChange={setReason}
        isRequired={!mine}
        errorMessage={
          tried && !mine && !reason.trim() ? t('notes.fields.reasonRequired') : undefined
        }
      />
    </ActionDialog>
  );
}

function NoteItem({
  note,
  mine,
  onEdit,
  onDelete,
}: {
  note: Note;
  mine: boolean;
  onEdit: () => void;
  onDelete: () => void;
}) {
  const { t } = useTranslation('work');
  const fmt = useFormat();
  return (
    <li className={styles.note} data-mine={mine || undefined}>
      <div className={styles.head}>
        <span className={styles.author}>{authorOf(note.createdBy)}</span>
        <span className={styles.meta}>{fmt.dateTime(note.createdAt)}</span>
        <VisibilityPill visibility={note.visibility} />
        {note.edited ? <HistoryPopover note={note} /> : null}
        <span className={styles.spacer} />
        {note.canEdit ? (
          <Button variant="ghost" size="sm" icon={Pencil} onPress={onEdit}>
            {t('notes.edit.action')}
          </Button>
        ) : null}
        {note.canDelete ? (
          <Button variant="danger-ghost" size="sm" icon={Trash2} onPress={onDelete}>
            {t('notes.delete.action')}
          </Button>
        ) : null}
      </div>
      <p className={styles.body}>{note.body}</p>
    </li>
  );
}

function Composer({ objectRef }: { objectRef: string }) {
  const { t } = useTranslation('work');
  const { keyFor, release } = useIdempotencyKey();
  const options = useVisibilityOptions();
  const create = useCreateNote(objectRef);
  const [body, setBody] = useState('');
  const [visibility, setVisibility] = useState<string>('STAFF');
  const [tried, setTried] = useState(false);

  const submit = async () => {
    setTried(true);
    if (!body.trim()) return;
    const request = { objectRef, body: body.trim(), visibility };
    try {
      await create.mutateAsync({ body: request, key: keyFor(request) });
      release();
      setBody('');
      setTried(false);
      announce(t('notes.add.done'));
    } catch {
      // Shown under the form; the text is kept for the retry.
    }
  };

  return (
    <form
      className={styles.composer}
      onSubmit={(event) => {
        event.preventDefault();
        void submit();
      }}
    >
      <TextField
        label={t('notes.fields.newNote')}
        multiline
        minRows={3}
        maxLength={maxBody}
        value={body}
        onChange={setBody}
        placeholder={t('notes.add.placeholder')}
        errorMessage={tried && !body.trim() ? t('notes.fields.bodyRequired') : undefined}
        onSubmit={() => void submit()}
      />
      <div className={styles.composerRow}>
        <div className={styles.visibility}>
          <Select
            label={t('notes.fields.visibility')}
            options={options}
            value={visibility}
            onChange={(v) => {
              if (v) setVisibility(v);
            }}
          />
        </div>
        <Button type="submit" variant="primary" isLoading={create.isPending}>
          {t('notes.add.submit')}
        </Button>
      </div>
      {create.isError ? <ProblemBanner error={create.error} title={t('notes.add.failed')} /> : null}
    </form>
  );
}

/**
 * Notes on one business object (wrk.Note.*): newest first, add, search, edit (author, 24 hours) with the history of
 * earlier texts, soft delete (a manager gives a reason for someone else's note), and CSV export for managers. Shared
 * by the policy, claim and party files and the task page; renders nothing for roles without note permissions.
 */
export function NotesPanel({ subjectModule, subjectType, subjectId, title }: NotesPanelProps) {
  const { t } = useTranslation('work');
  const session = useDevSession();
  const roles = session?.user.roles ?? [];
  const allowed = roles.some((r) => noteRoles.some((p) => p === r));
  const canExport = roles.some((r) => noteExportRoles.some((p) => p === r));
  const objectRef = `${subjectModule}/${subjectType}/${subjectId}`;
  const [text, setText] = useState('');
  const [q, setQ] = useState('');
  const [editing, setEditing] = useState<Note | null>(null);
  const [deleting, setDeleting] = useState<Note | null>(null);
  const notes = useNotes(objectRef, q, allowed);
  const exporter = useExportNotes();
  const exportKey = useIdempotencyKey();

  useEffect(() => {
    const handle = window.setTimeout(() => {
      setQ(text);
    }, 300);
    return () => {
      window.clearTimeout(handle);
    };
  }, [text]);

  if (!allowed) return null;
  const searching = q.trim() !== '';
  const me = session?.user.id ?? '';
  const isMine = (note: Note) => authorOf(note.createdBy) === me;

  const download = async () => {
    const request = { objectRef, ...(searching ? { query: q.trim() } : {}) };
    try {
      const file = await exporter.mutateAsync({ body: request, key: exportKey.keyFor(request) });
      exportKey.release();
      const url = URL.createObjectURL(new Blob([file.content], { type: file.contentType }));
      const link = document.createElement('a');
      link.href = url;
      link.download = file.fileName;
      link.click();
      URL.revokeObjectURL(url);
    } catch {
      // Shown below the search box.
    }
  };

  return (
    <Section
      title={title ?? t('notes.title')}
      {...(notes.data ? { count: notes.data.length } : {})}
      actions={
        canExport ? (
          <Button
            size="sm"
            icon={Download}
            isLoading={exporter.isPending}
            onPress={() => void download()}
          >
            {t('notes.export')}
          </Button>
        ) : null
      }
    >
      <div className={styles.panel}>
        <Composer objectRef={objectRef} />
        <SearchField
          aria-label={t('notes.search.label')}
          placeholder={t('notes.search.placeholder')}
          value={text}
          onChange={setText}
          onClear={() => {
            setText('');
            setQ('');
          }}
        />
        {exporter.isError ? (
          <ProblemBanner error={exporter.error} title={t('notes.exportFailed')} />
        ) : null}
        <QueryView query={notes}>
          {(rows) =>
            rows.length === 0 ? (
              <div className={styles.empty}>
                <strong>{searching ? t('notes.search.none') : t('notes.empty.title')}</strong>
                <span>{searching ? t('notes.search.noneBody') : t('notes.empty.body')}</span>
              </div>
            ) : (
              <>
                {searching ? (
                  <Banner
                    variant="info"
                    live="none"
                    title={t('notes.search.showing', { count: rows.length })}
                  />
                ) : null}
                <ul className={styles.list} aria-label={title ?? t('notes.title')}>
                  {rows.map((note) => (
                    <NoteItem
                      key={note.id}
                      note={note}
                      mine={isMine(note)}
                      onEdit={() => {
                        setEditing(note);
                      }}
                      onDelete={() => {
                        setDeleting(note);
                      }}
                    />
                  ))}
                </ul>
                {notes.hasNextPage ? (
                  <Button
                    variant="ghost"
                    isLoading={notes.isFetchingNextPage}
                    onPress={() => void notes.fetchNextPage()}
                  >
                    {t('notes.loadMore')}
                  </Button>
                ) : null}
              </>
            )
          }
        </QueryView>
      </div>
      {editing ? (
        <EditDialog
          note={editing}
          objectRef={objectRef}
          onClose={() => {
            setEditing(null);
          }}
        />
      ) : null}
      {deleting ? (
        <DeleteDialog
          note={deleting}
          mine={isMine(deleting)}
          objectRef={objectRef}
          onClose={() => {
            setDeleting(null);
          }}
        />
      ) : null}
    </Section>
  );
}
