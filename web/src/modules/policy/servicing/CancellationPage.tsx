import { parseDate } from '@internationalized/date';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import type { PolicyGetResponse } from '../../../api/types';
import {
  Banner,
  Button,
  Checkbox,
  DatePicker,
  Dialog,
  EmptyState,
  KeyValueList,
  SegmentedControl,
  Select,
  TextField,
  announce,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { rememberRecent } from '../../staff/recent';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { TermStatusPill } from '../TermStatusPill';
import {
  createCancellation,
  type CancellationKind,
  type CancellationCreateRequest,
  type ServicingPreview,
} from './api';
import {
  rememberScheduledCancellation,
  scheduleCancellation,
  type CancellationScheduleRequest,
} from '../lifecycle/api';
import { changeInstant, lastDayOfTerm } from './logic';
import { ServicingPreviewView } from './ServicingPreviewView';
import { ServicingProblem } from './ServicingProblem';
import { useServicingPolicy } from './useServicingPolicy';
import { addDays, athensToday } from '../../quote/time';

/** Cancellation sources the slice accepts (D-SL3-11: only the policyholder's request). */
const sources = ['Policyholder'] as const;
/** Reason codes of the illustrative reason list (the configured list is not served by an endpoint yet). */
const reasonCodes = [
  'CUSTOMER_REQUEST',
  'VEHICLE_SOLD',
  'VEHICLE_SCRAPPED',
  'INSURER_SWITCH',
  'OTHER',
] as const;

type Busy = null | 'preview' | 'bind';

/** Cancellation (SCR-POL-14 subset): a record page in the claim-file pattern, with the refund breakdown and the confirm. */
export function CancellationPage() {
  const { policyId = '' } = useParams();
  const policy = useServicingPolicy(policyId);
  return (
    <div className={styles.page}>
      <QueryView query={policy}>
        {(data) => <CancellationForm key={policyId} data={data} />}
      </QueryView>
    </div>
  );
}

function CancellationForm({ data }: { data: PolicyGetResponse }) {
  const { t } = useTranslation('policy');
  const fmt = useFormat();
  const { policy, term } = data;
  const status = policy.status ?? term?.state;
  const cancellable =
    term !== undefined && (term.state === 'IN_FORCE' || term.state === 'SCHEDULED');
  const scheduled = term?.state === 'SCHEDULED';

  const [source, setSource] = useState<string>(sources[0]);
  const [reason, setReason] = useState<string | null>(null);
  const [kind, setKind] = useState<CancellationKind>(scheduled ? 'FLAT' : 'STANDARD');
  const [requestRef, setRequestRef] = useState('');
  const [previewRequest, setPreviewRequest] = useState<
    CancellationCreateRequest | CancellationScheduleRequest | null
  >(null);
  const [preview, setPreview] = useState<ServicingPreview | null>(null);
  const [busy, setBusy] = useState<Busy>(null);
  const [error, setError] = useState<{ error: unknown; title: string } | null>(null);
  const [bound, setBound] = useState<{
    servicingPreview: ServicingPreview;
    scheduled?: { jobId: string; effectiveAt: string };
  } | null>(null);
  const [when, setWhen] = useState<'NOW' | 'LATER'>('NOW');
  const [laterDate, setLaterDate] = useState('');
  const [confirmOpen, setConfirmOpen] = useState(false);
  const [confirmed, setConfirmed] = useState(false);
  const [touched, setTouched] = useState(false);

  const createKey = useIdempotencyKey();
  const bindKey = useIdempotencyKey();
  /** «Now» is fixed per request so that a retry sends an identical payload (same key). */
  const instant = useRef<string | null>(null);

  const locked = previewRequest !== null;
  const reasonMissing = reason === null;
  const later = when === 'LATER' && term?.state === 'IN_FORCE';
  const laterMissing = later && laterDate === '';

  const previewRefund = async () => {
    setTouched(true);
    if (reasonMissing || laterMissing || !term) return;
    setError(null);
    setBusy('preview');
    try {
      instant.current ??= changeInstant(athensToday());
      const common = {
        policyId: policy.policyId,
        source,
        reasonCode: reason,
        ...(requestRef.trim() ? { requestRef: requestRef.trim() } : {}),
      };
      const request = later
        ? { ...common, effectiveAt: changeInstant(laterDate) }
        : { ...common, effectiveAt: instant.current, kind };
      const created = later
        ? await scheduleCancellation(request, createKey.keyFor(request), true)
        : await createCancellation(
            request as CancellationCreateRequest,
            createKey.keyFor(request),
            true,
          );
      createKey.release();
      setPreviewRequest(request);
      setPreview(created.servicingPreview);
      announce(t('servicing.cancel.preview.ready'));
    } catch (cause) {
      setError({ error: cause, title: t('servicing.cancel.preview.failed') });
    } finally {
      setBusy(null);
    }
  };

  const bind = async () => {
    if (!previewRequest || !term || !confirmed || busy !== null) return;
    setError(null);
    setBusy('bind');
    try {
      const response =
        'kind' in previewRequest
          ? await createCancellation(previewRequest, bindKey.keyFor(previewRequest))
          : await scheduleCancellation(previewRequest, bindKey.keyFor(previewRequest));
      bindKey.release();
      setConfirmOpen(false);
      setConfirmed(false);
      if ('jobId' in response) {
        rememberScheduledCancellation(policy.policyId, response.jobId);
        setBound({
          servicingPreview: response.servicingPreview,
          scheduled: { jobId: response.jobId, effectiveAt: response.effectiveAt },
        });
      } else {
        setBound(response);
      }
      rememberRecent('policy', policy.policyId);
      announce(t('servicing.cancel.bound.title'));
    } catch (cause) {
      setConfirmOpen(false);
      setConfirmed(false);
      setError({ error: cause, title: t('servicing.cancel.confirm.failed') });
    } finally {
      setBusy(null);
    }
  };

  const header = (
    <PageHeader
      overline={[t('servicing.cancel.overline'), policy.productCode].join(' · ')}
      title={t('servicing.cancel.title')}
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

  if (!cancellable) {
    return (
      <>
        {header}
        <EmptyState
          kind="first-use"
          headingLevel={2}
          headline={t('servicing.cancel.notCancellable.title')}
          description={t('servicing.cancel.notCancellable.body')}
          action={
            <LinkButton variant="primary" to={`/policies/${policy.policyId}`}>
              {t('servicing.back')}
            </LinkButton>
          }
        />
      </>
    );
  }

  return (
    <>
      {header}
      {error ? <ServicingProblem error={error.error} title={error.title} /> : null}
      {bound ? (
        <>
          <Banner
            variant="success"
            live="status"
            title={t(
              bound.scheduled ? 'servicing.cancel.scheduled.title' : 'servicing.cancel.bound.title',
            )}
          >
            {bound.scheduled
              ? t('servicing.cancel.scheduled.body', {
                  date: fmt.date(bound.scheduled.effectiveAt),
                })
              : t('servicing.cancel.bound.body')}
          </Banner>
          <ServicingPreviewView preview={bound.servicingPreview} artefactHash={term.artefactHash} />
          <div className={styles.actions}>
            <LinkButton variant="primary" to={`/policies/${policy.policyId}`}>
              {t('servicing.openPolicy')}
            </LinkButton>
          </div>
        </>
      ) : (
        <>
          <div className={styles.grid}>
            <Section title={t('servicing.cancel.request.title')}>
              <div className={styles.stack}>
                <Select
                  label={t('servicing.cancel.request.source')}
                  isRequired
                  isDisabled={locked}
                  options={sources.map((s) => ({
                    id: s,
                    label: t(`servicing.cancel.sources.${s}`),
                  }))}
                  value={source}
                  onChange={(value) => {
                    if (value) setSource(value);
                  }}
                  helperText={t('servicing.cancel.request.sourceHelp')}
                />
                <Select
                  label={t('servicing.cancel.request.reason')}
                  isRequired
                  isDisabled={locked}
                  options={reasonCodes.map((c) => ({
                    id: c,
                    label: t(`servicing.cancel.reasons.${c}`),
                  }))}
                  value={reason}
                  onChange={setReason}
                  helperText={t('servicing.cancel.request.reasonHelp')}
                  {...(touched && reasonMissing
                    ? { errorMessage: t('servicing.cancel.request.reasonRequired') }
                    : {})}
                />
                {term.state === 'IN_FORCE' ? (
                  <SegmentedControl
                    label={t('servicing.cancel.request.when')}
                    isDisabled={locked}
                    value={when}
                    onChange={(value) => {
                      setWhen(value as 'NOW' | 'LATER');
                    }}
                    options={[
                      { id: 'NOW', label: t('servicing.cancel.when.NOW') },
                      { id: 'LATER', label: t('servicing.cancel.when.LATER') },
                    ]}
                  />
                ) : null}
                {later ? (
                  <DatePicker
                    label={t('servicing.cancel.request.laterDate')}
                    description={t('servicing.cancel.request.laterHelp')}
                    isRequired
                    isReadOnly={locked}
                    minValue={parseDate(addDays(athensToday(), 1))}
                    maxValue={parseDate(
                      term.period.to ? lastDayOfTerm(term.period.to) : addDays(athensToday(), 365),
                    )}
                    value={laterDate ? parseDate(laterDate) : null}
                    onChange={(value) => {
                      setLaterDate(value ? value.toString() : '');
                    }}
                    {...(touched && laterMissing
                      ? { errorMessage: t('servicing.cancel.request.laterRequired') }
                      : {})}
                  />
                ) : (
                  <SegmentedControl
                    label={t('servicing.cancel.request.kind')}
                    isDisabled={locked}
                    value={kind}
                    onChange={(value) => {
                      setKind(value as CancellationKind);
                    }}
                    options={[
                      {
                        id: 'STANDARD',
                        label: t('servicing.cancel.kinds.STANDARD'),
                        ...(scheduled
                          ? { disabledReason: t('servicing.cancel.kinds.standardScheduled') }
                          : {}),
                      },
                      {
                        id: 'FLAT',
                        label: t('servicing.cancel.kinds.FLAT'),
                        ...(!scheduled
                          ? { disabledReason: t('servicing.cancel.kinds.flatInForce') }
                          : {}),
                      },
                    ]}
                  />
                )}
                <p className={styles.muted}>
                  {later
                    ? t('servicing.cancel.request.laterNote')
                    : t(
                        kind === 'FLAT'
                          ? 'servicing.cancel.request.flatHelp'
                          : 'servicing.cancel.request.nowHelp',
                      )}
                </p>
                <TextField
                  label={t('servicing.cancel.request.requestRef')}
                  helperText={t('servicing.cancel.request.requestRefHelp')}
                  isReadOnly={locked}
                  value={requestRef}
                  onChange={setRequestRef}
                />
                <div className={styles.actions}>
                  <Button
                    variant="primary"
                    isLoading={busy === 'preview'}
                    isDisabled={locked}
                    onPress={() => void previewRefund()}
                  >
                    {t('servicing.cancel.request.preview')}
                  </Button>
                </div>
              </div>
            </Section>
            <Section title={t('servicing.cancel.policy.title')}>
              <KeyValueList
                aria-label={t('servicing.cancel.policy.title')}
                items={[
                  {
                    id: 'number',
                    label: t('servicing.cancel.policy.number'),
                    value: policy.policyNumber,
                    kind: 'mono',
                  },
                  {
                    id: 'plate',
                    label: t('risk.plate'),
                    value: data.riskTree?.vehicles[0]?.plate ?? null,
                    kind: 'mono',
                  },
                  {
                    id: 'product',
                    label: t('term.product'),
                    value: `${policy.productCode} ${term.productVersion}`.trim(),
                    kind: 'mono',
                  },
                  {
                    id: 'plan',
                    label: t('term.plan'),
                    value: t(`servicing.paymentPlan.${term.paymentPlanRef}`, {
                      defaultValue: term.paymentPlanRef,
                    }),
                  },
                ]}
              />
            </Section>
          </div>
          {preview ? (
            <>
              <ServicingPreviewView preview={preview} artefactHash={term.artefactHash} />
              <div className={styles.actions}>
                <Button
                  variant="danger"
                  isLoading={busy === 'bind'}
                  onPress={() => {
                    setConfirmOpen(true);
                  }}
                >
                  {t('servicing.cancel.confirm.commit')}
                </Button>
              </div>
            </>
          ) : (
            <p className={styles.muted}>{t('servicing.cancel.preview.emptyBody')}</p>
          )}
        </>
      )}
      <Dialog
        title={t('servicing.cancel.confirm.dialog.title')}
        tone="danger"
        isDestructive
        isOpen={confirmOpen}
        isBusy={busy === 'bind'}
        onOpenChange={(open) => {
          setConfirmOpen(open);
          if (!open) setConfirmed(false);
        }}
        closeOnAction={false}
        primaryAction={{
          label: t('servicing.cancel.confirm.dialog.confirm'),
          variant: 'danger',
          ...(confirmed
            ? {}
            : { disabledReason: t('servicing.cancel.confirm.dialog.confirmRequired') }),
          onAction: () => {
            if (confirmed) void bind();
          },
        }}
      >
        <p>
          {t('servicing.cancel.confirm.dialog.body', {
            refund: preview ? fmt.money(preview.refundDue) : '',
          })}
        </p>
        <Checkbox isSelected={confirmed} onChange={setConfirmed}>
          {t('servicing.cancel.confirm.dialog.check')}
        </Checkbox>
      </Dialog>
    </>
  );
}
