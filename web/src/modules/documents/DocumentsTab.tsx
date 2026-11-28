import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import {
  EmptyState,
  dateColumn,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../design-system';
import { Section } from '../staff/PageHeader';
import { QueryView } from '../staff/QueryView';
import { SimpleTable } from '../staff/SimpleTable';
import { DocumentMarkers, DocumentStatusPill } from './DocumentMarkers';
import { useDocumentSearch, useSubjectDocuments, type DocumentView } from './api';
import local from './documents.module.css';

export interface DocumentsTabProps {
  /** Module code of the subject, upper case (POL, CLM, PTY, ...). */
  subjectModule: string;
  /** Subject type as the API knows it (Policy, Claim, Party, ...). */
  subjectType: string;
  /** Business id of the subject (not a personal-data value). */
  subjectId: string;
  /**
   * Party who is the addressee of the documents about this subject (the policyholder of a policy, the party itself on
   * the party file). Letters are often filed under a billing case or a request rather than the policy, so the tab also
   * lists what was addressed to this party; those rows show their subject.
   */
  recipientPartyId?: string;
  /** Section title; defaults to «Documents». */
  title?: string;
}

/**
 * Documents about one object (doc.Document.listForObject): number, type, status with markers, medium, language and
 * date. A row opens the document (deliveries, evidence, archive, reprint). Shared by the policy, claim and party files
 * and by the documents subject page.
 */
export function DocumentsTab({
  subjectModule,
  subjectType,
  subjectId,
  recipientPartyId,
  title,
}: DocumentsTabProps) {
  const { t } = useTranslation('documents');
  const navigate = useNavigate();
  const objectRef = `${subjectModule}/${subjectType}/${subjectId}`;
  const bySubject = useSubjectDocuments(objectRef);
  // A failed or forbidden second read leaves the subject's own documents on screen.
  const byRecipient = useDocumentSearch(
    { recipientPartyId: recipientPartyId ?? '' },
    undefined,
    100,
    !!recipientPartyId,
  );
  const merged = useMemo(() => {
    if (!bySubject.data) return undefined;
    const rows = new Map<string, DocumentView>();
    for (const d of bySubject.data.items) rows.set(d.documentId, d);
    for (const d of byRecipient.data?.items ?? [])
      if (!rows.has(d.documentId)) rows.set(d.documentId, d);
    return [...rows.values()].sort((a, b) => b.createdAt.localeCompare(a.createdAt));
  }, [bySubject.data, byRecipient.data]);
  const query = {
    data: merged,
    isPending: bySubject.isPending,
    isError: bySubject.isError,
    error: bySubject.error,
    refetch: bySubject.refetch,
  };
  const heading = title ?? t('subject.documents');

  const columns = useMemo<DataColumn<DocumentView>[]>(
    () => [
      identifierColumn<DocumentView>('number', t('columns.number'), (d) => d.documentNumber),
      textColumn<DocumentView>('type', t('columns.type'), (d) => d.documentType),
      ...(recipientPartyId
        ? [
            textColumn<DocumentView>('subject', t('detail.subject'), (d) =>
              d.subject === objectRef ? '—' : (d.subject.split('/')[1] ?? d.subject),
            ),
          ]
        : []),
      statusColumn<DocumentView>(
        'status',
        t('columns.status'),
        (d) => d.status,
        (d) => (
          <span className={local.markers}>
            <DocumentStatusPill status={d.status} />
            <DocumentMarkers document={d} bare />
          </span>
        ),
      ),
      textColumn<DocumentView>('medium', t('columns.medium'), (d) =>
        t(`media.${d.medium}`, { defaultValue: d.medium }),
      ),
      dateColumn<DocumentView>('created', t('columns.created'), (d) => d.createdAt),
    ],
    [t, recipientPartyId, objectRef],
  );

  return (
    <Section family="brand" title={heading} count={merged?.length}>
      <QueryView query={query} notFoundMessage={t('subject.notFound')}>
        {(items) => (
          <SimpleTable<DocumentView>
            aria-label={heading}
            columns={columns}
            data={items}
            getRowId={(d) => d.documentId}
            getRowLabel={(d) => d.documentNumber}
            onOpen={(d) => {
              void navigate(`/documents/${d.documentId}`);
            }}
            emptyState={
              <EmptyState
                kind="first-use"
                illustration={<></>}
                headingLevel={3}
                headline={t('subject.emptyTitle')}
                description={t('subject.emptyBody')}
              />
            }
          />
        )}
      </QueryView>
    </Section>
  );
}
