import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import { inboundManagerRoles, inboundRoles } from '../../../auth/roles';
import { useDevSession } from '../../../dev-auth/devAuth';

const base = '/api/wrk/v1/inbound-documents';

export const inboundStates = [
  'QUARANTINED',
  'CLEAN',
  'INFECTED',
  'VERIFIED',
  'REJECTED',
  'SPLIT',
] as const;
export type InboundState = (typeof inboundStates)[number];

/** Limits of wrk.InboundDocument.submit (InboundService): 20 files per intake, 5 MB each, this extension allow-list. */
export const maxFiles = 20;
export const maxFileBytes = 5 * 1024 * 1024;
export const allowedExtensions = [
  '.pdf',
  '.png',
  '.jpg',
  '.jpeg',
  '.tif',
  '.tiff',
  '.docx',
  '.xlsx',
  '.txt',
  '.csv',
];

/** Document classes offered for manual keying (the API stores any code of up to 64 characters). */
export const documentClasses = [
  'CLAIM_FORM',
  'POLICE_REPORT',
  'MEDICAL_REPORT',
  'ID_DOCUMENT',
  'POLICY_APPLICATION',
  'INVOICE',
  'BANK_PROOF',
  'CORRESPONDENCE',
  'OTHER',
] as const;

/** The inbound document as WRK sends it (`document` of the loosely typed responses; declared from InboundView). */
export interface InboundDoc {
  id: string;
  envelopeId: string;
  inboundNumber: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  contentHash: string;
  state: InboundState;
  scanVerdict?: string | null;
  scanSignature?: string | null;
  scanner?: string | null;
  channel: string;
  suggestedClass?: string | null;
  documentClass?: string | null;
  objectRef?: string | null;
  keyedData: Record<string, unknown>;
  sender: Record<string, unknown>;
  parentId?: string | null;
  pageRange?: string | null;
  rejectReason?: string | null;
  archiveId?: string | null;
  redactedArchiveId?: string | null;
  legalHold: boolean;
  redacted: boolean;
  createdBy: string;
  createdAt: string;
  updatedAt: string;
  verifiedBy?: string | null;
  verifiedAt?: string | null;
  recordVersion: number;
}

interface ListPage {
  items: { document: InboundDoc }[];
  nextCursor?: string | null;
}

/** Everyone who holds one of the staff roles that WRK grants wrk.InboundDocument.* to. */
export function useCanUseInbound(): boolean {
  const roles = useDevSession()?.user.roles ?? [];
  return roles.some((r) => inboundRoles.some((p) => p === r));
}

/** Managers may relink, redact and export (the API refuses other roles). */
export function useIsInboundManager(): boolean {
  const roles = useDevSession()?.user.roles ?? [];
  return roles.some((r) => inboundManagerRoles.some((p) => p === r));
}

export const inboundKeys = { all: ['wrk', 'inbound'] as const };

/** wrk.InboundDocument.list with the optional state filter, keyset «load more». */
export function useInboundList(state: InboundState | null) {
  return useInfiniteQuery({
    queryKey: [...inboundKeys.all, 'list', state ?? 'ALL'],
    initialPageParam: null as string | null,
    queryFn: ({ signal, pageParam }) =>
      apiRequest<ListPage>(base, {
        query: { ...(state ? { state } : {}), ...(pageParam ? { cursor: pageParam } : {}) },
        signal,
      }),
    getNextPageParam: (last) => last.nextCursor ?? undefined,
    select: (data) => ({ documents: data.pages.flatMap((p) => p.items.map((i) => i.document)) }),
  });
}

/** Reads a file as base64 (no data-URL prefix), the way wrk.InboundDocument.submit takes content. */
export function readBase64(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onerror = () => {
      reject(reader.error ?? new Error('read failed'));
    };
    reader.onload = () => {
      const text = typeof reader.result === 'string' ? reader.result : '';
      resolve(text.slice(text.indexOf(',') + 1));
    };
    reader.readAsDataURL(file);
  });
}

export interface SubmitFile {
  fileName: string;
  contentType: string;
  content: string;
}

export interface SubmitResult {
  envelopeId: string;
  documentIds: string[];
  inboundNumbers: string[];
}

// eslint-disable-next-line @typescript-eslint/no-unnecessary-type-parameters -- TVars and TResult type the wrappers's mutation
function useInboundCommand<TVars, TResult>(path: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ body, key }: { body: TVars; key: string }) =>
      apiRequest<TResult>(`${base}/${path}`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: inboundKeys.all });
    },
  });
}

export interface SubmitBody {
  files: SubmitFile[];
  channel: string;
  sender: Record<string, unknown>;
  envelopeMetadata: Record<string, unknown>;
  suggestedClass?: string;
  link?: string;
}

/** wrk.InboundDocument.submit: one envelope of files, each scanned before it is stored. */
export function useSubmitInbound() {
  return useInboundCommand<SubmitBody, SubmitResult>('submit');
}

export interface VerifyBody {
  id: string;
  documentClass: string;
  data: Record<string, string>;
  objectRef?: string;
  recordVersion: number;
}

/** wrk.InboundDocument.verify: the clerk's manual keying (document class, data, linked object). */
export function useVerifyInbound() {
  return useInboundCommand<VerifyBody, { document: InboundDoc }>('verify');
}

export interface SplitPart {
  pageRange: string;
  documentClass?: string;
}

/** wrk.InboundDocument.split: page ranges only (the bytes are not split). */
export function useSplitInbound() {
  return useInboundCommand<{ id: string; parts: SplitPart[] }, unknown>('split');
}

/** wrk.InboundDocument.link (first link) and wrk.InboundDocument.relink (managers; a reason is needed). */
export function useLinkInbound(relink: boolean) {
  return useInboundCommand<{ id: string; objectRef: string; reason?: string }, unknown>(
    relink ? 'relink' : 'link',
  );
}

export function useRejectInbound() {
  return useInboundCommand<{ id: string; reason: string }, unknown>('reject');
}

/** wrk.InboundDocument.redact (managers): a redacted file stored next to the original, which stays under hold. */
export function useRedactInbound() {
  return useInboundCommand<
    { id: string; reason: string; content: string; fileName: string },
    unknown
  >('redact');
}

export function useReprocessInbound() {
  return useInboundCommand<{ id: string }, unknown>('reprocess');
}

interface ExportResult {
  document: { fileName: string; contentType: string; rows: number; content: string };
}

/** wrk.InboundDocument.export (managers): CSV of the metadata, returned as text. */
export function useExportInbound() {
  return useMutation({
    mutationFn: ({ state, key }: { state: InboundState | null; key: string }) =>
      apiRequest<ExportResult>(`${base}/export`, {
        method: 'POST',
        body: state ? { state } : {},
        idempotencyKey: key,
      }),
  });
}

/** Saves text as a file in the browser. */
export function saveText(fileName: string, contentType: string, content: string): void {
  const url = URL.createObjectURL(new Blob([content], { type: contentType }));
  try {
    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    document.body.append(link);
    link.click();
    link.remove();
  } finally {
    URL.revokeObjectURL(url);
  }
}

/** One document by id (wrk.InboundDocument.get), refreshed after a command. */
export function useInboundDoc(id: string | null) {
  return useQuery({
    queryKey: [...inboundKeys.all, 'one', id],
    enabled: id !== null,
    queryFn: ({ signal }) =>
      apiRequest<{ document: InboundDoc }>(`${base}/${encodeURIComponent(id ?? '')}`, { signal }),
    select: (r) => r.document,
  });
}
