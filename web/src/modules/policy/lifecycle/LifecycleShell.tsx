import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import type { PolicyGetResponse } from '../../../api/types';
import { Banner, Button, Checkbox, Dialog, EmptyState, announce } from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader } from '../../staff/PageHeader';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { TermStatusPill } from '../TermStatusPill';
import { ServicingProblem } from '../servicing/ServicingProblem';

/** Header of a lifecycle page: the policy record, its term and a way back to the file. */
export function LifecycleHeader({
  data,
  overline,
  title,
}: {
  data: PolicyGetResponse;
  overline: string;
  title: string;
}) {
  const { t } = useTranslation('policy');
  const fmt = useFormat();
  const { policy, term } = data;
  const status = policy.status ?? term?.state;
  return (
    <PageHeader
      overline={[overline, policy.productCode].join(' · ')}
      title={title}
      recordId={policy.policyNumber}
      subtitle={status ? <TermStatusPill state={status} /> : undefined}
      facts={
        term
          ? [
              { id: 'from', label: t('term.from'), value: fmt.date(term.period.from) },
              {
                id: 'to',
                label: t('term.to'),
                value: term.period.to ? fmt.date(term.period.to) : t('term.open'),
              },
            ]
          : []
      }
      actions={
        <LinkButton variant="secondary" to={`/policies/${policy.policyId}`}>
          {t('servicing.back')}
        </LinkButton>
      }
    />
  );
}

/** The state the policy is in does not allow this action: said plainly, with the way back. */
export function NotAvailable({
  policyId,
  title,
  body,
}: {
  policyId: string;
  title: string;
  body: string;
}) {
  const { t } = useTranslation('policy');
  return (
    <EmptyState
      kind="first-use"
      headingLevel={2}
      headline={title}
      description={body}
      action={
        <LinkButton variant="primary" to={`/policies/${policyId}`}>
          {t('servicing.back')}
        </LinkButton>
      }
    />
  );
}

/**
 * Check then confirm, the pattern of the cancellation page for commands that have no money preview: «Check» sends the
 * command with dryRun (the server runs every rule and rolls back), «Confirm» sends it for real after an explicit tick.
 * The request is built once per check, so the confirm sends exactly what was checked.
 */
export function CheckAndConfirm<R>({
  policyId,
  build,
  formKey,
  run,
  texts,
  tone = 'brand',
  onDone,
  children,
}: {
  policyId: string;
  /** The request from the form, or null (after the form shows what is missing). */
  build: () => R | null;
  /** Changes whenever the form changes: a checked request is dropped and has to be checked again. */
  formKey: string;
  run: (request: R, key: string, dryRun: boolean) => Promise<unknown>;
  texts: {
    check: string;
    checked: string;
    checkedBody: string;
    commit: string;
    dialogTitle: string;
    dialogBody: string;
    dialogCheck: string;
    done: string;
    doneBody: string;
    failed: string;
  };
  tone?: 'brand' | 'danger';
  onDone?: () => void;
  children: ReactNode;
}) {
  const { t } = useTranslation('policy');
  const [request, setRequest] = useState<R | null>(null);
  const [busy, setBusy] = useState<null | 'check' | 'commit'>(null);
  const [error, setError] = useState<unknown>(null);
  const [confirmOpen, setConfirmOpen] = useState(false);
  const [ticked, setTicked] = useState(false);
  const [done, setDone] = useState(false);
  const [seenKey, setSeenKey] = useState(formKey);
  if (seenKey !== formKey) {
    setSeenKey(formKey);
    setRequest(null);
  }
  const checkKey = useIdempotencyKey();
  const commitKey = useIdempotencyKey();

  const check = async () => {
    const next = build();
    if (!next) return;
    setError(null);
    setBusy('check');
    try {
      await run(next, checkKey.keyFor(next), true);
      checkKey.release();
      setRequest(next);
      announce(texts.checked);
    } catch (cause) {
      setRequest(null);
      setError(cause);
    } finally {
      setBusy(null);
    }
  };

  const commit = async () => {
    if (!request || !ticked || busy) return;
    setError(null);
    setBusy('commit');
    try {
      await run(request, commitKey.keyFor(request), false);
      commitKey.release();
      setConfirmOpen(false);
      setDone(true);
      announce(texts.done);
      onDone?.();
    } catch (cause) {
      setConfirmOpen(false);
      setError(cause);
    } finally {
      setTicked(false);
      setBusy(null);
    }
  };

  if (done) {
    return (
      <>
        <Banner variant="success" live="status" title={texts.done}>
          {texts.doneBody}
        </Banner>
        <div className={styles.actions}>
          <LinkButton variant="primary" to={`/policies/${policyId}`}>
            {t('servicing.openPolicy')}
          </LinkButton>
        </div>
      </>
    );
  }

  return (
    <>
      {error ? <ServicingProblem error={error} title={texts.failed} /> : null}
      <div className={styles.stack}>{children}</div>
      {request ? (
        <Banner variant="success" live="status" title={texts.checked}>
          {texts.checkedBody}
        </Banner>
      ) : null}
      <div className={styles.actions}>
        <Button
          variant={request ? 'secondary' : 'primary'}
          isLoading={busy === 'check'}
          onPress={() => void check()}
        >
          {texts.check}
        </Button>
        {request ? (
          <Button
            variant={tone === 'danger' ? 'danger' : 'primary'}
            onPress={() => {
              setConfirmOpen(true);
            }}
          >
            {texts.commit}
          </Button>
        ) : null}
      </div>
      <Dialog
        title={texts.dialogTitle}
        tone={tone}
        isOpen={confirmOpen}
        isBusy={busy === 'commit'}
        onOpenChange={(open) => {
          setConfirmOpen(open);
          if (!open) setTicked(false);
        }}
        closeOnAction={false}
        primaryAction={{
          label: texts.commit,
          variant: tone === 'danger' ? 'danger' : 'primary',
          ...(ticked ? {} : { disabledReason: t('lifecycle.confirmRequired') }),
          onAction: () => void commit(),
        }}
      >
        <p>{texts.dialogBody}</p>
        <Checkbox isSelected={ticked} onChange={setTicked}>
          {texts.dialogCheck}
        </Checkbox>
      </Dialog>
    </>
  );
}
