import {
  useInfiniteQuery,
  useMutation,
  useQuery,
  useQueryClient,
  type QueryClient,
} from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';

const wrk = '/api/wrk/v1';

export type NoteVisibility = 'STAFF' | 'MANAGERS' | 'PRIVATE';
export const noteVisibilities: readonly NoteVisibility[] = ['STAFF', 'MANAGERS', 'PRIVATE'];

/**
 * One note as WRK sends it (`note` of every wrk.Note.* result). The generated contract types that member as
 * «Unspecified» (and the request schemas as bare objects), so the shape is declared here from NoteView.
 * TODO(hardening): type the wrk.yaml note schemas and use the generated types.
 */
export interface Note {
  id: string;
  objectRef: string;
  visibility: NoteVisibility;
  body: string;
  version: number;
  createdBy: string;
  createdAt: string;
  updatedAt: string;
  edited: boolean;
  deleted: boolean;
  deletedAt: string | null;
  deletedBy: string | null;
  deleteReason: string | null;
  recordVersion: number;
  canEdit: boolean;
  canDelete: boolean;
}

/** One stored version of a note's text (wrk.Note.history, oldest first). */
export interface NoteVersion {
  version: number;
  body: string;
  visibility: NoteVisibility;
  editedBy: string;
  editedAt: string;
}

interface Page<T> {
  items: { note: T }[];
  nextCursor?: string | null;
}

export interface NoteExport {
  fileName: string;
  contentType: string;
  rows: number;
  content: string;
}

export const noteKeys = {
  object: (objectRef: string) => ['wrk', 'notes', objectRef] as const,
  list: (objectRef: string, q: string) => ['wrk', 'notes', objectRef, 'list', q] as const,
  history: (id: string) => ['wrk', 'noteHistory', id] as const,
};

/**
 * The notes of one object, newest first (wrk.Note.list), or those matching a text (wrk.Note.search, accent and case
 * insensitive) when `q` is not blank. Pages are loaded with «Load more».
 */
export function useNotes(objectRef: string, q: string, enabled = true) {
  const text = q.trim();
  return useInfiniteQuery({
    queryKey: noteKeys.list(objectRef, text),
    enabled,
    retry: false,
    initialPageParam: null as string | null,
    queryFn: ({ signal, pageParam }) =>
      apiRequest<Page<Note>>(text ? `${wrk}/notes/search` : `${wrk}/notes`, {
        query: {
          objectRef,
          ...(text ? { q: text } : {}),
          ...(pageParam ? { cursor: pageParam } : {}),
        },
        signal,
      }),
    getNextPageParam: (last) => last.nextCursor ?? undefined,
    select: (data) => data.pages.flatMap((page) => page.items.map((item) => item.note)),
  });
}

/** wrk.Note.history of one note: every stored version, oldest first. Read when the popover opens. */
export function useNoteHistory(id: string, enabled: boolean) {
  return useQuery({
    queryKey: noteKeys.history(id),
    enabled,
    queryFn: ({ signal }) =>
      apiRequest<Page<NoteVersion>>(`${wrk}/notes/history`, { query: { id }, signal }),
    select: (page) => page.items.map((item) => item.note),
  });
}

const refresh = (client: QueryClient, objectRef: string) =>
  client.invalidateQueries({ queryKey: noteKeys.object(objectRef) });

interface Command<TBody> {
  body: TBody;
  key: string;
}

/** wrk.Note.create. */
export function useCreateNote(objectRef: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ body, key }: Command<{ objectRef: string; body: string; visibility: string }>) =>
      apiRequest<{ note: Note }>(`${wrk}/notes`, { method: 'POST', body, idempotencyKey: key }),
    onSuccess: () => refresh(client, objectRef),
  });
}

/** wrk.Note.edit: adds a version (author, within 24 hours); `recordVersion` guards against a stale copy. */
export function useEditNote(objectRef: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({
      body,
      key,
    }: Command<{ id: string; body: string; visibility: string; recordVersion: number }>) =>
      apiRequest<{ note: Note }>(`${wrk}/notes/edit`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: async (_result, { body }) => {
      await client.invalidateQueries({ queryKey: noteKeys.history(body.id) });
      await refresh(client, objectRef);
    },
  });
}

/** wrk.Note.delete (soft). A reason is required when deleting someone else's note (managers). */
export function useDeleteNote(objectRef: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ body, key }: Command<{ id: string; reason?: string }>) =>
      apiRequest<{ note: Note }>(`${wrk}/notes/delete`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: () => refresh(client, objectRef),
  });
}

/** wrk.Note.export: the object's notes (optionally filtered) as CSV text; managers only. */
export function useExportNotes() {
  return useMutation({
    mutationFn: async ({ body, key }: Command<{ objectRef: string; query?: string }>) =>
      (
        await apiRequest<{ note: NoteExport }>(`${wrk}/notes/export`, {
          method: 'POST',
          body,
          idempotencyKey: key,
        })
      ).note,
  });
}
