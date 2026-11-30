import { parseDate } from '@internationalized/date';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import type { ClaimView } from '../../../api/types';
import {
  Button,
  DatePicker,
  EmptyState,
  Select,
  StatusPill,
  TextField,
  announce,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { compareMoney } from '../../../format';
import { PartySearchPanel } from '../../party/PartySearchPanel';
import { PartyName } from '../../reinsurance/PartyName';
import { Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { ActionDialog } from '../ActionDialog';
import {
  useCancelService,
  useDecideInvoice,
  useRequestService,
  useServices,
  useSubmitInvoice,
  useUpdateService,
  type ServiceView,
  type VendorInvoiceView,
} from './api';

const types = ['REPAIRER', 'ASSESSOR', 'TOW'] as const;
const semantic = {
  REQUESTED: 'info',
  ACCEPTED: 'warning',
  COMPLETED: 'success',
  CANCELLED: 'read-only',
} as const;
const invoiceSemantic = {
  SUBMITTED: 'info',
  REFERRED: 'pending-approval',
  APPROVED: 'success',
  REJECTED: 'error',
} as const;
const cancelReasons = ['CUSTOMER_REQUEST', 'VENDOR_UNAVAILABLE', 'DUPLICATE', 'OTHER'] as const;
const rejectReasons = ['NOT_AS_QUOTED', 'DUPLICATE_INVOICE', 'WORK_NOT_DONE', 'OTHER'] as const;

function positive(amount: string): boolean {
  return /^\d+(\.\d{1,2})?$/.test(amount) && compareMoney(amount, '0.00') > 0;
}

function RequestDialog({ claim, onClose }: { claim: ClaimView; onClose: () => void }) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useRequestService(claim.summary.claimId);
  const [type, setType] = useState<string | null>(null);
  const [vendor, setVendor] = useState<{ id: string; name: string } | null>(null);
  const [estimate, setEstimate] = useState('');
  const [on, setOn] = useState('');
  const [tried, setTried] = useState(false);

  const submit = async () => {
    setTried(true);
    if (!type || !vendor || (estimate && !positive(estimate))) return;
    const request = {
      claimId: claim.summary.claimId,
      serviceType: type as (typeof types)[number],
      vendorPartyId: vendor.id,
      ...(estimate ? { estimate: { amount: estimate, currency: 'EUR' } } : {}),
      ...(on ? { scheduledFor: on } : {}),
    };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('svc.requested'));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };

  return (
    <ActionDialog
      title={t('svc.request.title')}
      lead={t('svc.request.lead')}
      submitLabel={t('svc.request.submit')}
      failedTitle={t('svc.request.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <div className={styles.grid}>
        <Select
          label={t('svc.request.type')}
          isRequired
          options={types.map((x) => ({ id: x, label: t(`svc.types.${x}`) }))}
          value={type}
          onChange={setType}
          {...(tried && !type ? { errorMessage: t('svc.request.errors.type') } : {})}
        />
        <TextField
          label={t('svc.request.estimate')}
          inputMode="decimal"
          value={estimate}
          onChange={setEstimate}
          {...(tried && estimate && !positive(estimate)
            ? { errorMessage: t('svc.request.errors.estimate') }
            : {})}
        />
        <DatePicker
          label={t('svc.request.scheduled')}
          value={on ? parseDate(on) : null}
          onChange={(v) => {
            setOn(v ? v.toString() : '');
          }}
        />
      </div>
      {vendor ? (
        <p>
          <span>{vendor.name}</span>{' '}
          <Button
            variant="secondary"
            size="sm"
            onPress={() => {
              setVendor(null);
            }}
          >
            {t('svc.request.change')}
          </Button>
        </p>
      ) : (
        <>
          <PartySearchPanel
            pickOnClick
            label={t('svc.request.vendor')}
            onOpen={(party) => {
              setVendor({ id: party.partyId, name: party.displayName });
            }}
          />
          {tried ? <p role="alert">{t('svc.request.errors.vendor')}</p> : null}
        </>
      )}
    </ActionDialog>
  );
}

function CancelDialog({
  claimId,
  service,
  onClose,
}: {
  claimId: string;
  service: ServiceView;
  onClose: () => void;
}) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useCancelService(claimId);
  const [reason, setReason] = useState<string | null>(null);
  const [tried, setTried] = useState(false);
  const submit = async () => {
    setTried(true);
    if (!reason) return;
    const request = {
      serviceId: service.serviceId,
      reasonCode: reason,
      expectedRecordVersion: service.recordVersion,
    };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('svc.cancelled'));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };
  return (
    <ActionDialog
      title={t('svc.cancel.title')}
      lead={t('svc.cancel.lead')}
      submitLabel={t('svc.cancel.submit')}
      failedTitle={t('svc.cancel.failed')}
      tone="danger"
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <Select
        label={t('svc.cancel.reason')}
        isRequired
        options={cancelReasons.map((r) => ({ id: r, label: t(`svc.cancel.reasons.${r}`) }))}
        value={reason}
        onChange={setReason}
        {...(tried && !reason ? { errorMessage: t('svc.cancel.errors.reason') } : {})}
      />
    </ActionDialog>
  );
}

function InvoiceDialog({
  claimId,
  service,
  onDone,
  onClose,
}: {
  claimId: string;
  service: ServiceView;
  onDone: (invoice: VendorInvoiceView) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useSubmitInvoice(claimId);
  const [number, setNumber] = useState('');
  const [date, setDate] = useState('');
  const [amount, setAmount] = useState('');
  const [tried, setTried] = useState(false);
  const submit = async () => {
    setTried(true);
    if (!number.trim() || !date || !positive(amount)) return;
    const request = {
      serviceId: service.serviceId,
      invoiceNumber: number.trim(),
      invoiceDate: date,
      amount: { amount, currency: service.estimate?.currency ?? 'EUR' },
    };
    try {
      const response = await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      onDone(response.invoice);
      announce(t('svc.invoice.submitted'));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };
  return (
    <ActionDialog
      title={t('svc.invoice.title')}
      lead={t('svc.invoice.lead')}
      submitLabel={t('svc.invoice.submit')}
      failedTitle={t('svc.invoice.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <div className={styles.grid}>
        <TextField
          label={t('svc.invoice.number')}
          mono
          isRequired
          value={number}
          onChange={setNumber}
          {...(tried && !number.trim() ? { errorMessage: t('svc.invoice.errors.number') } : {})}
        />
        <DatePicker
          label={t('svc.invoice.date')}
          isRequired
          value={date ? parseDate(date) : null}
          onChange={(v) => {
            setDate(v ? v.toString() : '');
          }}
          {...(tried && !date ? { errorMessage: t('svc.invoice.errors.date') } : {})}
        />
        <TextField
          label={t('svc.invoice.amount')}
          inputMode="decimal"
          isRequired
          value={amount}
          onChange={setAmount}
          {...(tried && !positive(amount) ? { errorMessage: t('svc.invoice.errors.amount') } : {})}
        />
      </div>
    </ActionDialog>
  );
}

function DecideDialog({
  claimId,
  invoice,
  decision,
  onDone,
  onClose,
}: {
  claimId: string;
  invoice: VendorInvoiceView;
  decision: 'APPROVE' | 'REJECT';
  onDone: (invoice: VendorInvoiceView) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useDecideInvoice(claimId);
  const [reason, setReason] = useState<string | null>(null);
  const [tried, setTried] = useState(false);
  const reject = decision === 'REJECT';
  const submit = async () => {
    setTried(true);
    if (reject && !reason) return;
    const request = {
      invoiceId: invoice.invoiceId,
      expectedRecordVersion: invoice.recordVersion,
      decision,
      ...(reject && reason ? { reasonCode: reason } : {}),
    };
    try {
      const response = await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      onDone(response.invoice);
      announce(t(`svc.decide.done.${decision}`));
      onClose();
    } catch {
      // Shown in the dialog (a referral needs a higher authority).
    }
  };
  return (
    <ActionDialog
      title={t(`svc.decide.title.${decision}`, { number: invoice.invoiceNumber })}
      lead={t(`svc.decide.lead.${decision}`)}
      submitLabel={t(`svc.decide.submit.${decision}`)}
      failedTitle={t('svc.decide.failed')}
      tone={reject ? 'danger' : 'brand'}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      {reject ? (
        <Select
          label={t('svc.decide.reason')}
          isRequired
          options={rejectReasons.map((r) => ({ id: r, label: t(`svc.decide.reasons.${r}`) }))}
          value={reason}
          onChange={setReason}
          {...(tried && !reason ? { errorMessage: t('svc.decide.errors.reason') } : {})}
        />
      ) : null}
    </ActionDialog>
  );
}

/**
 * Vendors tab of the claim file: service requests (repairer, assessor, tow) with accept / complete / cancel, and
 * the vendor invoices of this session. CLM has no invoice list yet, so invoices show from the submit / decide
 * responses until the page is reloaded (TODO(hardening): list endpoint, then the /claims/vendor-invoices inbox).
 */
export function VendorsTab({ claim }: { claim: ClaimView }) {
  const { t } = useTranslation('claims');
  const fmt = useFormat();
  const claimId = claim.summary.claimId;
  const query = useServices(claimId);
  const update = useUpdateService(claimId);
  const { keyFor, release } = useIdempotencyKey();
  const open = claim.summary.status === 'OPEN';
  const [requesting, setRequesting] = useState(false);
  const [cancelling, setCancelling] = useState<ServiceView | null>(null);
  const [invoicing, setInvoicing] = useState<ServiceView | null>(null);
  const [deciding, setDeciding] = useState<{
    invoice: VendorInvoiceView;
    decision: 'APPROVE' | 'REJECT';
  } | null>(null);
  const [invoices, setInvoices] = useState<VendorInvoiceView[]>([]);
  const remember = (invoice: VendorInvoiceView) => {
    setInvoices((all) => [invoice, ...all.filter((i) => i.invoiceId !== invoice.invoiceId)]);
  };

  const move = (service: ServiceView, status: 'ACCEPTED' | 'COMPLETED') => {
    const request = {
      serviceId: service.serviceId,
      body: { expectedRecordVersion: service.recordVersion, status },
    };
    update.mutate(
      { request, key: keyFor(request) },
      {
        onSuccess: () => {
          release();
          announce(t(`svc.moved.${status}`));
        },
      },
    );
  };

  const columns = useMemo<DataColumn<ServiceView>[]>(
    () => [
      textColumn<ServiceView>('type', t('svc.columns.type'), (s) =>
        t(`svc.types.${s.serviceType}`),
      ),
      {
        ...textColumn<ServiceView>('vendor', t('svc.columns.vendor'), (s) => s.vendorName ?? '—'),
        size: 300,
      },
      statusColumn<ServiceView>(
        'status',
        t('svc.columns.status'),
        (s) => s.status,
        (s) => <StatusPill semantic={semantic[s.status]} text={t(`svc.statuses.${s.status}`)} />,
      ),
      textColumn<ServiceView>('estimate', t('svc.columns.estimate'), (s) => fmt.money(s.estimate)),
      textColumn<ServiceView>('scheduled', t('svc.columns.scheduled'), (s) =>
        fmt.date(s.scheduledFor),
      ),
      textColumn<ServiceView>(
        'payee',
        t('svc.columns.payee'),
        (s) =>
          s.maskedIban
            ? `${s.maskedIban}${s.payeeVerification ? ` · ${s.payeeVerification}` : ''}`
            : '—',
        { size: 220 },
      ),
      {
        id: 'actions',
        header: t('svc.columns.actions'),
        enableSorting: false,
        meta: { label: t('svc.columns.actions') },
        cell: ({ row }) => {
          const s = row.original;
          if (s.status === 'CANCELLED' || !open) return null;
          return (
            <span className={styles.row}>
              {s.status === 'REQUESTED' ? (
                <Button
                  size="sm"
                  variant="secondary"
                  isDisabled={update.isPending}
                  onPress={() => {
                    move(s, 'ACCEPTED');
                  }}
                >
                  {t('svc.actions.accept')}
                </Button>
              ) : null}
              {s.status === 'ACCEPTED' ? (
                <Button
                  size="sm"
                  variant="secondary"
                  isDisabled={update.isPending}
                  onPress={() => {
                    move(s, 'COMPLETED');
                  }}
                >
                  {t('svc.actions.complete')}
                </Button>
              ) : null}
              {s.status === 'COMPLETED' ? (
                <Button
                  size="sm"
                  variant="secondary"
                  onPress={() => {
                    setInvoicing(s);
                  }}
                >
                  {t('svc.actions.invoice')}
                </Button>
              ) : (
                <Button
                  size="sm"
                  variant="secondary"
                  onPress={() => {
                    setCancelling(s);
                  }}
                >
                  {t('svc.actions.cancel')}
                </Button>
              )}
            </span>
          );
        },
      },
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps -- move() only reads stable mutation helpers
    [t, fmt, open, update.isPending],
  );

  return (
    <div className={styles.stack}>
      <Section
        title={t('svc.title')}
        meta={t('svc.meta')}
        actions={
          open ? (
            <Button
              size="sm"
              onPress={() => {
                setRequesting(true);
              }}
            >
              {t('svc.request.action')}
            </Button>
          ) : null
        }
      >
        <QueryView query={query}>
          {(data) => (
            <SimpleTable<ServiceView>
              aria-label={t('svc.title')}
              columns={columns}
              data={data.items ?? []}
              getRowId={(s) => s.serviceId}
              emptyState={
                <EmptyState
                  kind="first-use"
                  headingLevel={3}
                  illustration={<></>}
                  headline={t('svc.emptyTitle')}
                  description={t('svc.emptyBody')}
                />
              }
            />
          )}
        </QueryView>
        {update.isError ? <p role="alert">{t('svc.updateFailed')}</p> : null}
      </Section>
      <Section
        title={t('svc.invoice.section')}
        meta={t('svc.invoice.meta')}
        count={invoices.length}
      >
        {invoices.length === 0 ? (
          <p className={styles.muted}>{t('svc.invoice.none')}</p>
        ) : (
          <div className={styles.stack}>
            {invoices.map((i) => (
              <div key={i.invoiceId} className={styles.row}>
                <span>
                  <strong>{i.invoiceNumber}</strong> · <PartyName partyId={i.vendorPartyId} /> ·{' '}
                  {fmt.money(i.amount)} · {fmt.date(i.invoiceDate)}
                </span>
                <StatusPill
                  semantic={invoiceSemantic[i.status]}
                  text={t(`svc.invoice.statuses.${i.status}`)}
                />
                {i.referralReason ? (
                  <span className={styles.muted}>
                    {t(`svc.invoice.referral.${i.referralReason}`)}
                  </span>
                ) : null}
                {i.status === 'REFERRED' || i.status === 'SUBMITTED' ? (
                  <>
                    <Button
                      size="sm"
                      onPress={() => {
                        setDeciding({ invoice: i, decision: 'APPROVE' });
                      }}
                    >
                      {t('svc.decide.approve')}
                    </Button>
                    <Button
                      size="sm"
                      variant="secondary"
                      onPress={() => {
                        setDeciding({ invoice: i, decision: 'REJECT' });
                      }}
                    >
                      {t('svc.decide.reject')}
                    </Button>
                  </>
                ) : null}
              </div>
            ))}
          </div>
        )}
      </Section>
      {requesting ? (
        <RequestDialog
          claim={claim}
          onClose={() => {
            setRequesting(false);
          }}
        />
      ) : null}
      {cancelling ? (
        <CancelDialog
          claimId={claimId}
          service={cancelling}
          onClose={() => {
            setCancelling(null);
          }}
        />
      ) : null}
      {invoicing ? (
        <InvoiceDialog
          claimId={claimId}
          service={invoicing}
          onDone={remember}
          onClose={() => {
            setInvoicing(null);
          }}
        />
      ) : null}
      {deciding ? (
        <DecideDialog
          claimId={claimId}
          invoice={deciding.invoice}
          decision={deciding.decision}
          onDone={remember}
          onClose={() => {
            setDeciding(null);
          }}
        />
      ) : null}
    </div>
  );
}
