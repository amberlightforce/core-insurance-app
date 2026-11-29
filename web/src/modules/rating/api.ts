import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../api/client';
import type { components as Rat } from '../../api/generated/rat';

/**
 * Rating artefacts, rate-table import and worksheets (BO-RAT-14) on the rat.* API (BO-RAT-02, -04, -05, -06, -07).
 * The generated worksheet/validation responses are open objects, so the shapes the screens read are typed here.
 * TODO(hardening): the artefact manifest carries only `stepCount`; list the step definitions once the API exposes them.
 */
type Schemas = Rat['schemas'];

export type ArtefactItem = Schemas['RatingArtifactListItem'];
export type ArtefactManifest = Schemas['RatingArtifactManifest'];
export type ArtefactStatus = Schemas['RatingArtifactStatus'];
export type GoldenRun = Schemas['GoldenSuiteRunResponse'];
export type GoldenRebaseline = Schemas['GoldenSuiteRequestRebaselineResponse'];

export type Lifecycle = ArtefactStatus['lifecycle'];
export const lifecycles: Lifecycle[] = [
  'DRAFT',
  'SUBMITTED',
  'APPROVED',
  'SCHEDULED',
  'ACTIVE',
  'SUPERSEDED',
  'WITHDRAWN',
];

export const isIllustrative = (dataStatus: string | undefined): boolean =>
  dataStatus === 'ILLUSTRATIVE_TEST_DATA';

export const isHash = (value: string): boolean => /^[0-9a-f]{64}$/.test(value.trim());

interface Page<T> {
  items: T[];
  nextCursor?: string | null;
}

const base = '/api/rat/v1';

export function useArtefacts(filter: { status: string; dataStatus: string; productCode: string }) {
  return useQuery({
    queryKey: ['rat', 'artefacts', filter],
    queryFn: ({ signal }) =>
      apiRequest<Page<ArtefactItem>>(`${base}/rating-artifacts`, {
        query: { limit: 200, ...filter },
        signal,
      }),
  });
}

export function useArtefact(hash: string) {
  return useQuery({
    queryKey: ['rat', 'artefact', hash],
    queryFn: ({ signal }) =>
      apiRequest<ArtefactItem>(`${base}/rating-artifacts/${encodeURIComponent(hash)}`, { signal }),
  });
}

export type ArtefactCommand = 'submit' | 'return' | 'schedule' | 'cancel-schedule' | 'rollback';

/** The release commands of one artefact (BO-RAT-06); every success refreshes the catalogue. */
export function useArtefactCommand() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({
      name,
      body,
      key,
    }: {
      name: ArtefactCommand;
      body: Record<string, unknown>;
      key: string;
    }) =>
      apiRequest<Record<string, unknown>>(`${base}/rating-artifacts/${name}`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['rat'] }),
  });
}

export function useGoldenRun() {
  return useMutation({
    mutationFn: (artefactHash: string) =>
      apiRequest<GoldenRun>(`${base}/golden-suites/run`, {
        method: 'POST',
        body: { artefactHash },
        idempotencyKey: crypto.randomUUID(),
      }),
  });
}

export function useRequestRebaseline() {
  return useMutation({
    mutationFn: ({ body, key }: { body: { artefactHash: string; reason: string }; key: string }) =>
      apiRequest<GoldenRebaseline>(`${base}/golden-suites/request-rebaseline`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
  });
}

// --- Rate-table import -------------------------------------------------------------------------------------

export interface TableFinding {
  severity: string;
  code: string;
  row?: number | null;
  column?: string | null;
  message: string;
}

export interface TableVersion {
  code?: string;
  version?: string;
  hash?: string | null;
  dataStatus?: string;
  ruleCount?: number;
  created?: boolean;
}

export interface TableDiff {
  identical?: boolean;
  from?: { hash: string; version?: string };
  to?: { hash: string; version?: string };
  metadata?: unknown[];
  addedRules?: unknown[];
  removedRules?: unknown[];
  changedCells?: { rule?: string; column?: string; from?: unknown; to?: unknown }[];
  reordered?: boolean;
}

export interface TableValidation {
  tableVersion?: TableVersion;
  validationReport?: { valid: boolean; errors: TableFinding[]; warnings: TableFinding[] };
  diff?: TableDiff | null;
}

export interface ImportInput {
  csv: string;
  mapping: Record<string, unknown>;
}

const importBody = ({ csv, mapping }: ImportInput) => ({
  file: { format: 'csv', content: csv },
  mapping,
});

export function useValidateTable() {
  return useMutation({
    mutationFn: (input: ImportInput) =>
      apiRequest<TableValidation>(`${base}/rate-tables/validate`, {
        method: 'POST',
        body: importBody(input),
      }),
  });
}

export function useImportTable() {
  return useMutation({
    mutationFn: ({ input, key }: { input: ImportInput; key: string }) =>
      apiRequest<TableValidation>(`${base}/rate-tables/import`, {
        method: 'POST',
        body: importBody(input),
        idempotencyKey: key,
      }),
  });
}

export function useTableDiff(from: string, to: string) {
  return useQuery({
    queryKey: ['rat', 'diff', from, to],
    enabled: isHash(from) && isHash(to),
    queryFn: ({ signal }) =>
      apiRequest<{ diff: TableDiff }>(`${base}/rate-tables/diff`, { query: { from, to }, signal }),
  });
}

// --- Worksheets --------------------------------------------------------------------------------------------

export interface Localised {
  el?: string;
  en?: string;
}

export interface WorksheetStep {
  step: string;
  kind: string;
  rule?: string | null;
  table?: string | null;
  tableHash?: string | null;
  value?: string | null;
  before: string;
  after: string;
  applied: boolean;
  explanation?: Localised;
}

export interface WorksheetLine {
  segmentId: string;
  elementId?: string;
  coverageCode: string;
  chargeType: string;
  annualPremium: string;
  steps: WorksheetStep[];
}

export interface WorksheetTax {
  coverageCode: string;
  chargeType: string;
  base: string;
  rate: string;
  amount: string;
  taxClass?: string;
  provisional?: boolean;
  legalStatus?: string;
  legalSourceRef?: string;
}

export interface Worksheet {
  schema?: string;
  header: {
    mode?: string;
    notice?: string;
    currency: string;
    dataStatus?: string;
    productCode: string;
    productVersion: string;
    ratingArtefact?: string;
    ratingArtefactHash: string;
    configurationHash?: string;
    inputHash?: string;
    engineVersion?: string;
    ratingBasisDate?: string;
    transactionType?: string;
    tableHashes?: Record<string, string>;
  };
  lines: WorksheetLine[];
  taxes: WorksheetTax[];
  totals: { coveragePremium: string; tax: string; gross: string };
}

export interface WorksheetResponse {
  worksheet: Worksheet;
}

export interface ReperformResponse extends WorksheetResponse {
  matchResult: {
    match: boolean;
    storedHash: string;
    reperformedHash: string;
    storedIntact: boolean;
    ratingArtefactHash: string;
    drift: unknown[];
  };
}

export interface ExportResponse {
  document: {
    format: string;
    contentType: string;
    fileName: string;
    columns: string[];
    content: string;
  };
}

export function useWorksheet(id: string) {
  return useQuery({
    queryKey: ['rat', 'worksheet', id],
    queryFn: ({ signal }) =>
      apiRequest<WorksheetResponse>(`${base}/worksheets/${encodeURIComponent(id)}`, { signal }),
  });
}

export function useReperform() {
  return useMutation({
    mutationFn: (worksheetId: string) =>
      apiRequest<ReperformResponse>(`${base}/worksheets/reperform`, {
        method: 'POST',
        body: { worksheetId },
      }),
  });
}

export function useExport() {
  return useMutation({
    mutationFn: ({ worksheetId, format }: { worksheetId: string; format: 'CSV' | 'JSON' }) =>
      apiRequest<ExportResponse>(`${base}/worksheets/export`, {
        method: 'POST',
        body: { worksheetId, format },
      }),
  });
}

export function useAttach() {
  return useMutation({
    mutationFn: ({
      body,
      key,
    }: {
      body: { worksheetIds: string[]; transactionRef: string; policyRef?: string };
      key: string;
    }) =>
      apiRequest<Record<string, unknown>>(`${base}/worksheets/attach`, {
        method: 'POST',
        body,
        idempotencyKey: key,
      }),
  });
}

/** Downloads text the API returned (worksheet export) as a file. */
export function saveText(fileName: string, contentType: string, content: string): void {
  const url = URL.createObjectURL(new Blob([content], { type: contentType }));
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.click();
  URL.revokeObjectURL(url);
}
