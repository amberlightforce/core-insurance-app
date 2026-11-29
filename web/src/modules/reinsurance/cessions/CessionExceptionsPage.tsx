import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  Banner,
  Button,
  EmptyState,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import staff from '../../staff/staff.module.css';
import styles from '../Reinsurance.module.css';
import { accountantRole, currentUser, hasRole, managerRole } from '../roles';
import { useRiFormat } from '../useRiFormat';
import {
  assignException,
  rerunException,
  resolveException,
  useCessionExceptions,
  type ExceptionItem,
  type ExceptionResult,
} from './api';
import { CommandDialog } from './CommandDialog';
import { DeltaTable, ExceptionStatusPill } from './tables';
import { shortId } from './shortId';

type Action = 'assign' | 'resolve' | 'rerun';

/**
 * Cession exceptions («Εξαιρέσεις εκχώρησης»): premium lines the intake could not cede. Accountants and managers
 * assign an exception, rerun it (a clean replay resolves it) or resolve it by hand with a reason; resolve and rerun
 * start as a dry run. The server re-checks roles and state (a resolved exception cannot be touched again).
 */
export function CessionExceptionsPage() {
  const { t } = useTranslation('reinsurance');
  const fmt = useRiFormat();
  const { query, items } = useCessionExceptions();
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [dialog, setDialog] = useState<{ action: Action; item: ExceptionItem } | null>(null);
  const roles = currentUser().roles;
  const canAct = hasRole(roles, accountantRole) || hasRole(roles, managerRole);
  const selected = items.find((i) => i.exception.exceptionId === selectedId) ?? null;

  const columns = useMemo<DataColumn<ExceptionItem>[]>(
    () => [
      identifierColumn<ExceptionItem>(
        'code',
        t('cessions.exceptions.columns.code'),
        (i) => i.exception.code,
        { size: 200 },
      ),
      statusColumn<ExceptionItem>(
        'status',
        t('cessions.exceptions.columns.status'),
        (i) => i.exception.status,
        (i) => <ExceptionStatusPill status={i.exception.status} />,
        { size: 140 },
      ),
      textColumn<ExceptionItem>(
        'detail',
        t('cessions.exceptions.columns.detail'),
        (i) => i.exception.detail ?? '—',
        { size: 280 },
      ),
      identifierColumn<ExceptionItem>(
        'term',
        t('cessions.columns.term'),
        (i) => shortId(i.exception.termId),
        { size: 120 },
      ),
      textColumn<ExceptionItem>(
        'assignee',
        t('cessions.exceptions.columns.assignee'),
        (i) => i.exception.assignee ?? '—',
        { size: 150 },
      ),
      textColumn<ExceptionItem>(
        'reruns',
        t('cessions.exceptions.columns.reruns'),
        (i) => String(i.exception.rerunCount),
        { size: 90 },
      ),
      textColumn<ExceptionItem>(
        'recorded',
        t('cessions.columns.recorded'),
        (i) => fmt.dateTime(i.exception.recordedAt),
        { size: 170 },
      ),
    ],
    [t, fmt],
  );

  const ex = selected?.exception;
  const open = (action: Action) => {
    if (selected) setDialog({ action, item: selected });
  };

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('cessions.exceptions.title')}
        description={t('cessions.exceptions.lead')}
        actions={
          <LinkButton variant="secondary" to="/reinsurance/cessions">
            {t('cessions.title')}
          </LinkButton>
        }
      />
      {selected && ex ? (
        <Section
          title={t('cessions.exceptions.detail', { code: ex.code })}
          meta={<ExceptionStatusPill status={ex.status} />}
        >
          <p>{ex.detail ?? '—'}</p>
          {ex.status === 'RESOLVED' ? (
            <Banner variant="success" live="none" title={t('cessions.exceptions.resolvedTitle')}>
              {t('cessions.exceptions.resolvedBody', {
                resolution: t(`cessions.resolution.${ex.resolution ?? 'MANUAL'}`),
                at: fmt.dateTime(ex.resolvedAt),
                reason: ex.resolutionReason ?? '—',
              })}
            </Banner>
          ) : null}
          {ex.rerunOutcome ? (
            <Banner variant="warning" live="none" title={t('cessions.exceptions.outcomeTitle')}>
              {ex.rerunOutcome.code}
              {ex.rerunOutcome.detail ? ` — ${ex.rerunOutcome.detail}` : ''}
            </Banner>
          ) : null}
          {canAct && ex.status !== 'RESOLVED' ? (
            <div className={styles.filters}>
              <Button
                variant="secondary"
                onPress={() => {
                  open('assign');
                }}
              >
                {t('cessions.exceptions.assign.open')}
              </Button>
              <Button
                variant="secondary"
                onPress={() => {
                  open('rerun');
                }}
              >
                {t('cessions.exceptions.rerun.open')}
              </Button>
              <Button
                variant="secondary"
                onPress={() => {
                  open('resolve');
                }}
              >
                {t('cessions.exceptions.resolve.open')}
              </Button>
            </div>
          ) : null}
          <h3 className={styles.note}>{t('cessions.exceptions.deltas')}</h3>
          {selected.deltas.length > 0 ? (
            <DeltaTable deltas={selected.deltas} label={t('cessions.exceptions.deltas')} />
          ) : (
            <p>{t('cessions.exceptions.noDeltas')}</p>
          )}
        </Section>
      ) : null}
      <Section
        title={t('cessions.exceptions.section')}
        count={items.length}
        meta={t('cessions.exceptions.meta')}
      >
        <QueryView query={query}>
          {() => (
            <>
              {items.length === 0 ? (
                <EmptyState
                  kind="first-use"
                  headingLevel={3}
                  illustration={<></>}
                  headline={t('cessions.exceptions.emptyTitle')}
                  description={t('cessions.exceptions.emptyBody')}
                />
              ) : (
                <SimpleTable<ExceptionItem>
                  aria-label={t('cessions.exceptions.section')}
                  columns={columns}
                  data={items}
                  getRowId={(i) => i.exception.exceptionId}
                  getRowLabel={(i) => i.exception.code}
                  openOnClick
                  onOpen={(i) => {
                    setSelectedId(i.exception.exceptionId);
                  }}
                />
              )}
              {query.hasNextPage ? (
                <div>
                  <Button
                    variant="secondary"
                    isLoading={query.isFetchingNextPage}
                    onPress={() => {
                      void query.fetchNextPage();
                    }}
                  >
                    {t('cessions.list.loadMore')}
                  </Button>
                </div>
              ) : null}
            </>
          )}
        </QueryView>
        {items.length > 0 && !selected ? (
          <p className={styles.note}>{t('cessions.exceptions.pick')}</p>
        ) : null}
      </Section>
      {dialog ? (
        <ExceptionDialog
          {...dialog}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
    </div>
  );
}

function ExceptionDialog({
  action,
  item,
  onClose,
}: {
  action: Action;
  item: ExceptionItem;
  onClose: () => void;
}) {
  const { t } = useTranslation('reinsurance');
  const id = item.exception.exceptionId;
  const base = `cessions.exceptions.${action}`;
  return (
    <CommandDialog<ExceptionResult>
      title={t(`${base}.title`)}
      lead={t(`${base}.lead`, { code: item.exception.code })}
      submitLabel={t(`${base}.submit`)}
      failedTitle={t(`${base}.failed`)}
      doneMessage={t(`${base}.done`)}
      {...(action === 'assign' ? { assigneeLabel: t('cessions.exceptions.assignee') } : {})}
      reasonLabel={t(action === 'resolve' ? 'cessions.reason' : 'cessions.reasonOptional')}
      reasonRequired={action === 'resolve'}
      dryRunnable={action !== 'assign'}
      run={({ reason, assignee, dryRun, key }) =>
        action === 'assign'
          ? assignException(id, assignee, reason, key)
          : action === 'resolve'
            ? resolveException(id, reason, dryRun, key)
            : rerunException(id, reason, dryRun, key)
      }
      renderPreview={(result) => (
        <>
          <span>
            {t('cessions.exceptions.wouldBe', {
              status: t(`cessions.exceptionStatus.${result.exception.status}`),
            })}
          </span>
          {result.exception.rerunOutcome ? (
            <span>
              {result.exception.rerunOutcome.code}
              {result.exception.rerunOutcome.detail
                ? ` — ${result.exception.rerunOutcome.detail}`
                : ''}
            </span>
          ) : null}
        </>
      )}
      onClose={onClose}
    />
  );
}
