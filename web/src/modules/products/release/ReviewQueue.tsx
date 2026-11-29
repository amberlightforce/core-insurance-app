import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import type { ProductListItem, ProductVersionDiffResponse } from '../../../api/types';
import {
  Banner,
  Button,
  EmptyState,
  Select,
  StatusPill,
  TextField,
  actionsColumn,
  announce,
  dateColumn,
  identifierColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useProducts } from '../api';
import { releaseApprovalType, usePfcApprovals, useSignOffRelease, useVersionDiff } from './api';
import { releaseChangeSetId, releaseSubject, type Approval } from './subject';
import { WindowsNotice } from './WindowsNotice';

function DiffList({ diff }: { diff: ProductVersionDiffResponse }) {
  const { t } = useTranslation('products');
  if (diff.total === 0) return <p>{t('release.review.diffEmpty')}</p>;
  return (
    <div className={styles.stack}>
      <p>{t('release.review.diffTotal', { count: diff.total })}</p>
      {diff.groups.map((g) => (
        <section key={g.area} aria-label={g.area}>
          <h4>{g.area}</h4>
          <ul>
            {g.entries.map((e, i) => (
              <li key={`${e.path}-${String(i)}`}>
                <StatusPill
                  semantic={
                    e.class === 'ADDED' ? 'success' : e.class === 'REMOVED' ? 'error' : 'info'
                  }
                  text={t(`release.review.class.${e.class}`)}
                  announceChanges={false}
                />{' '}
                <code>{e.code ?? e.path}</code>
                {e.before !== undefined || e.after !== undefined ? (
                  <span className={styles.muted}>
                    {' '}
                    {e.before ?? '—'} → {e.after ?? '—'}
                  </span>
                ) : null}
              </li>
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}

/** Business-language diff (BO-PFC-03) between two Locked versions of the product: the baseline for the checker. */
function DiffPanel({ product }: { product: ProductListItem | undefined }) {
  const { t } = useTranslation('products');
  const locked = useMemo(
    () => (product?.versions ?? []).filter((v) => v.status === 'LOCKED').map((v) => v.version),
    [product],
  );
  const [pickedFrom, setFrom] = useState<string | null>(null);
  const [pickedTo, setTo] = useState<string | null>(null);
  // The products load after the dialog opens, so the defaults (newest two) are derived, not initial state.
  const from = pickedFrom ?? locked[1] ?? null;
  const to = pickedTo ?? locked[0] ?? null;
  const diff = useVersionDiff(product?.code ?? '', from, to);
  if (!product || locked.length < 2) {
    return <p className={styles.muted}>{t('release.review.diffNone')}</p>;
  }
  const options = locked.map((v) => ({ id: v, label: v }));
  return (
    <div className={styles.stack}>
      <h3>{t('release.review.diffTitle')}</h3>
      <p className={styles.muted}>{t('release.review.diffLead')}</p>
      <div className={styles.grid}>
        <Select
          label={t('release.review.diffFrom')}
          options={options}
          value={from}
          onChange={setFrom}
        />
        <Select label={t('release.review.diffTo')} options={options} value={to} onChange={setTo} />
      </div>
      {diff.isError ? <Banner variant="danger" title={t('release.review.diffFailed')} /> : null}
      {diff.data ? <DiffList diff={diff.data} /> : null}
    </div>
  );
}

function SignOffDialog({ approval, onClose }: { approval: Approval; onClose: () => void }) {
  const { t } = useTranslation('products');
  const { keyFor, release } = useIdempotencyKey();
  const products = useProducts();
  const subject = releaseSubject(approval);
  const product = (products.data?.items as ProductListItem[] | undefined)?.find(
    (p) => p.code === subject.product,
  );
  const changeSetId = releaseChangeSetId(approval);
  const [decision, setDecision] = useState<'APPROVE' | 'RETURN' | null>('APPROVE');
  const [comment, setComment] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = useSignOffRelease();

  const submit = async () => {
    setTried(true);
    if (!decision || !changeSetId || (decision === 'RETURN' && !comment.trim())) return;
    const request = { changeSetId, decision, comment: comment.trim() };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(
        t(`release.review.done.${decision}`, {
          product: subject.product,
          version: subject.version,
        }),
      );
      onClose();
    } catch {
      // The API's problem (maker is not checker, authority, stale) is shown in place by the dialog.
    }
  };

  return (
    <ActionDialog
      title={t('release.review.title', { product: subject.product, version: subject.version })}
      lead={t('release.review.lead', { maker: approval.request.maker.id })}
      submitLabel={t(`release.review.submit.${decision ?? 'APPROVE'}`)}
      failedTitle={t('release.review.failed')}
      tone={decision === 'RETURN' ? 'warning' : 'brand'}
      isBusy={mutation.isPending}
      error={null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      {/* The refusal (maker is not checker, authority, stale) leads the body so it is seen without scrolling. */}
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('release.review.failed')} />
      ) : null}
      <WindowsNotice />
      <DiffPanel product={product} />
      {!changeSetId ? <Banner variant="danger" title={t('release.review.noChangeSet')} /> : null}
      <Select
        label={t('release.review.decision')}
        isRequired
        options={[
          { id: 'APPROVE', label: t('release.review.decisions.APPROVE') },
          { id: 'RETURN', label: t('release.review.decisions.RETURN') },
        ]}
        value={decision}
        onChange={(v) => {
          setDecision(v as 'APPROVE' | 'RETURN' | null);
        }}
      />
      <TextField
        label={t('release.review.comment')}
        helperText={t('release.review.commentHelp')}
        multiline
        value={comment}
        onChange={setComment}
        {...(tried && decision === 'RETURN' && !comment.trim()
          ? { errorMessage: t('release.review.commentRequired') }
          : {})}
      />
    </ActionDialog>
  );
}

/** The checker's inbox of releases waiting for sign-off (PLT approvals of type PFC.Release). */
export function ReviewQueue() {
  const { t } = useTranslation('products');
  const query = usePfcApprovals(releaseApprovalType);
  const [open, setOpen] = useState<Approval | null>(null);
  const columns = useMemo<DataColumn<Approval>[]>(
    () => [
      identifierColumn<Approval>(
        'product',
        t('release.queue.product'),
        (a) => releaseSubject(a).product,
        { size: 160 },
      ),
      identifierColumn<Approval>(
        'version',
        t('release.queue.version'),
        (a) => releaseSubject(a).version,
        { size: 90 },
      ),
      textColumn<Approval>('maker', t('release.queue.maker'), (a) => a.request.maker.id),
      dateColumn<Approval>('at', t('release.queue.requestedAt'), (a) => a.request.requestedAt),
      actionsColumn<Approval>(t('release.queue.actions'), (a) => (
        <Button
          variant="secondary"
          size="sm"
          onPress={() => {
            setOpen(a);
          }}
        >
          {t('release.queue.review')}
        </Button>
      )),
    ],
    [t],
  );
  return (
    <div className={styles.stack}>
      <p className={styles.muted}>{t('release.queue.lead')}</p>
      <WindowsNotice />
      <QueryView query={query}>
        {(items) => (
          <SimpleTable<Approval>
            aria-label={t('release.queue.label')}
            columns={columns}
            data={items}
            getRowId={(a) => a.request.requestId}
            getRowLabel={(a) => `${releaseSubject(a).product} ${releaseSubject(a).version}`}
            emptyState={
              <EmptyState
                kind="first-use"
                headingLevel={3}
                headline={t('release.queue.emptyTitle')}
                description={t('release.queue.emptyBody')}
              />
            }
          />
        )}
      </QueryView>
      {open ? (
        <SignOffDialog
          approval={open}
          onClose={() => {
            setOpen(null);
          }}
        />
      ) : null}
    </div>
  );
}
