/** Wire shapes of fin.TaxReturn.* (IPT, BO-FIN-09) and fin.LevyReturn.* (BO-FIN-10); the two share one shape except the code field. */

export type ReturnKind = 'tax' | 'levy';
export type ReturnStatus = 'DRAFT' | 'REVIEWED' | 'FILED' | 'PAID';
export type Reconciliation = 'MATCHED' | 'EXPLAINED' | 'UNEXPLAINED';
/** Draft is split in two on screen: a draft that was submitted for review waits for a second user. */
export type ReturnStage = 'DRAFT' | 'SUBMITTED' | 'REVIEWED' | 'FILED' | 'PAID';

export interface ReturnAdjustment {
  adjustmentId: string;
  amount: string;
  reason: string;
  evidenceRef?: string | null;
  explainsReconciliation?: boolean | null;
  createdBy: string;
  createdAt: string;
}

export interface ReturnListItem {
  returnId: string;
  period: string;
  taxCode?: string;
  levyType?: string;
  versionNo: number;
  status: ReturnStatus;
  currency: string;
  netPayable: string;
  reconciliation: Reconciliation;
  provisional?: boolean | null;
  supersededByReturnId?: string | null;
  fileName?: string | null;
  filingReference?: string | null;
  filedAt?: string | null;
  paymentStatus?: string | null;
}

export interface ReturnView extends ReturnListItem {
  supersedesReturnId?: string | null;
  ledgerAmount: string;
  bilAmount: string;
  adjustmentsTotal: string;
  entryCount?: number | null;
  reconDifference?: string | null;
  reconExplanation?: string | null;
  legalStatus: string;
  provisional: boolean;
  contentHash?: string | null;
  fileHash?: string | null;
  approvalRequestId?: string | null;
  submittedBy?: string | null;
  submittedAt?: string | null;
  reviewedBy?: string | null;
  reviewedAt?: string | null;
  filedBy?: string | null;
  filedOn?: string | null;
  disbursementId?: string | null;
  createdBy?: string | null;
  createdAt?: string | null;
  adjustments?: ReturnAdjustment[] | null;
}

export interface ReturnFile {
  fileName: string;
  fileHash: string;
  contentType: string;
  content?: string | null;
}

/** The response of get and of every command: the return, the generated file (once there is one) and the BIL payment status. */
export interface ReturnEnvelope {
  return: ReturnView;
  file?: ReturnFile | null;
  paymentStatus?: string | null;
}

export interface ReturnPage {
  items: ReturnListItem[];
  nextCursor: string | null;
  limit?: number;
}

export type ReturnOperation =
  | 'recalculate'
  | 'add-adjustment'
  | 'generate-file'
  | 'transition'
  | 'record-filing'
  | 'request-payment';

export const codeOf = (r: {
  taxCode?: string | undefined;
  levyType?: string | undefined;
}): string => r.taxCode ?? r.levyType ?? '';

export function stageOf(
  r: Pick<ReturnView, 'status' | 'submittedAt' | 'approvalRequestId'>,
): ReturnStage {
  if (r.status === 'DRAFT') return r.submittedAt || r.approvalRequestId ? 'SUBMITTED' : 'DRAFT';
  return r.status;
}

export const isSettled = (legalStatus: string): boolean => legalStatus.toLowerCase() === 'settled';

export const detailPath = (kind: ReturnKind, id: string): string =>
  `/finance/returns/${encodeURIComponent(id)}${kind === 'levy' ? '?kind=levy' : ''}`;
