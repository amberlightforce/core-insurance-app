import { useTranslation } from 'react-i18next';

import {
  EmptyState,
  ErrorState,
  LoadingState,
  StatusPill,
  useRegionFormat,
} from '../../../design-system';
import { formatDate, formatDateTime } from '../../../format';
import { useApprovalHistory, useJobContingencies } from '../api';
import { useIssueTypeLabel } from './helpers';
import styles from './Workbench.module.css';

/** The issue history tab (uw.Approval.history): who decided or invalidated which issue, with the reason. */
export function IssueHistoryTab({ jobRef }: { jobRef: string }) {
  const { t } = useTranslation('underwriting');
  const region = useRegionFormat();
  const typeLabel = useIssueTypeLabel();
  const query = useApprovalHistory(jobRef);

  if (query.isPending) return <LoadingState immediate>{t('history.loading')}</LoadingState>;
  if (query.isError) {
    return (
      <ErrorState
        message={t('history.error')}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  }
  if (query.data.length === 0) {
    return (
      <EmptyState
        kind="first-use"
        illustration={<></>}
        headingLevel={3}
        headline={t('history.emptyTitle')}
        description={t('history.emptyBody')}
      />
    );
  }
  return (
    <ol className={styles.timeline} aria-label={t('history.label')}>
      {query.data.map((entry, index) => (
        <li key={`${entry.issueId}:${entry.at}:${String(index)}`} className={styles.timelineItem}>
          <div className={styles.timelineTop}>
            <b>{typeLabel(entry.issueType)}</b>
            <span className={styles.caption}>{formatDateTime(entry.at, region)}</span>
          </div>
          <p className={styles.timelineText}>
            {entry.event === 'DECIDED'
              ? t(`history.decided.${entry.decision ?? 'APPROVE'}`, {
                  name: entry.approver ?? t('history.unknownActor'),
                })
              : t('history.invalidated')}
          </p>
          {entry.reason ? (
            <p className={styles.timelineText}>{t('history.reason', { reason: entry.reason })}</p>
          ) : null}
          {entry.fingerprint ? (
            <p className={styles.mono} title={t('history.fingerprint')}>
              {entry.fingerprint.slice(0, 12)}
            </p>
          ) : null}
        </li>
      ))}
    </ol>
  );
}

/** The contingency list: the open conditions that still gate the job's bind or issue (blocking-status). */
export function ContingenciesTab({ jobRef }: { jobRef: string }) {
  const { t } = useTranslation('underwriting');
  const region = useRegionFormat();
  const query = useJobContingencies(jobRef);

  if (query.isPending) return <LoadingState immediate>{t('contingencies.loading')}</LoadingState>;
  if (query.isError) {
    return (
      <ErrorState
        message={t('contingencies.error')}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  }
  if (query.data.length === 0) {
    return (
      <EmptyState
        kind="first-use"
        illustration={<></>}
        headingLevel={3}
        headline={t('contingencies.emptyTitle')}
        description={t('contingencies.emptyBody')}
      />
    );
  }
  return (
    <ul className={styles.timeline} aria-label={t('contingencies.label')}>
      {query.data.map((entry) => (
        <li key={entry.contingencyId} className={styles.timelineItem}>
          <div className={styles.timelineTop}>
            <b>
              {t(`contingencies.types.${entry.contingencyType}`, {
                defaultValue: entry.contingencyType,
              })}
            </b>
            {entry.overdue ? (
              <StatusPill entity="uwIssue" state="rejected" size="sm" announceChanges={false} />
            ) : (
              <StatusPill entity="uwIssue" state="open" size="sm" announceChanges={false} />
            )}
          </div>
          <p className={styles.timelineText}>
            {t('contingencies.due', { date: formatDate(entry.dueDate, region) })}
            {' · '}
            {t(`contingencies.blocks.${entry.blockingPoint}`, {
              defaultValue: entry.blockingPoint,
            })}
          </p>
        </li>
      ))}
    </ul>
  );
}
