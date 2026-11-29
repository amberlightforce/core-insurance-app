import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import type {
  ApprovalListPage,
  ProductListItem,
  ProductVersionEmergencyFallbackResponse,
} from '../../../api/types';
import {
  Banner,
  Button,
  EmptyState,
  Select,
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
import { useFormat } from '../../staff/useFormat';
import styles from '../../staff/staff.module.css';
import { useProducts } from '../api';
import {
  fallbackApprovalType,
  useDecideFallback,
  usePfcApprovals,
  useRequestFallback,
} from './api';

type Approval = NonNullable<ApprovalListPage['items']>[number];

/** Authority panel: what the checker must hold to decide (PFC.EMERGENCY_CHANGE on the product line and jurisdiction). */
function AuthorityNote({ approval }: { approval?: Approval }) {
  const { t } = useTranslation('products');
  const codes = approval?.request.authority.codes ?? {};
  const scope = Object.values(codes).join(' / ');
  return (
    <Banner variant="info" title={t('release.fallback.authorityTitle')}>
      {t(scope ? 'release.fallback.authority' : 'release.fallback.authorityGeneric', {
        type: approval?.request.authority.type ?? 'PFC.EMERGENCY_CHANGE',
        scope,
      })}
    </Banner>
  );
}

function RequestDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation('products');
  const fmt = useFormat();
  const { keyFor, release } = useIdempotencyKey();
  const products = useProducts();
  const items = (products.data?.items ?? []) as ProductListItem[];
  const [code, setCode] = useState<string | null>(null);
  const [version, setVersion] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const [preview, setPreview] = useState<ProductVersionEmergencyFallbackResponse | null>(null);
  const mutation = useRequestFallback();
  const product = items.find((p) => p.code === code);
  const reasonOk = reason.trim().length >= 20 && reason.trim().length <= 128;

  const run = async (dryRun: boolean) => {
    setTried(true);
    if (!code || !version || !reasonOk) return;
    const request = { productCode: code, defectiveVersion: version, reason: reason.trim() };
    try {
      const res = await mutation.mutateAsync({
        request,
        dryRun,
        key: keyFor({ ...request, dryRun }),
      });
      if (dryRun) setPreview(res);
      else {
        release();
        announce(t('release.fallback.requested'));
        onClose();
      }
    } catch {
      // Shown in place.
    }
  };

  return (
    <ActionDialog
      title={t('release.fallback.requestTitle')}
      lead={t('release.fallback.requestLead')}
      submitLabel={t('release.fallback.requestSubmit')}
      failedTitle={t('release.fallback.requestFailed')}
      tone="danger"
      isBusy={mutation.isPending}
      error={null}
      onSubmit={() => void run(false)}
      onClose={onClose}
    >
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('release.fallback.requestFailed')} />
      ) : null}
      <AuthorityNote />
      <div className={styles.grid}>
        <Select
          label={t('release.fallback.product')}
          isRequired
          options={items.map((p) => ({ id: p.code, label: p.code }))}
          value={code}
          onChange={(v) => {
            setCode(v);
            setVersion(null);
            setPreview(null);
          }}
        />
        <Select
          label={t('release.fallback.defective')}
          isRequired
          isDisabled={!product}
          options={(product?.versions ?? [])
            .filter((v) => v.status === 'LOCKED')
            .map((v) => ({ id: v.version, label: v.version }))}
          value={version}
          onChange={(v) => {
            setVersion(v);
            setPreview(null);
          }}
        />
      </div>
      <TextField
        label={t('release.fallback.reason')}
        helperText={t('release.fallback.reasonHelp')}
        isRequired
        maxLength={128}
        value={reason}
        onChange={(v) => {
          setReason(v);
          setPreview(null);
        }}
        {...(tried && !reasonOk ? { errorMessage: t('release.fallback.reasonInvalid') } : {})}
      />
      <div className={styles.actions}>
        <Button variant="secondary" isLoading={mutation.isPending} onPress={() => void run(true)}>
          {t('release.fallback.preview')}
        </Button>
      </div>
      {preview?.preview ? (
        <Banner variant="warning" title={t('release.fallback.previewTitle')}>
          {t('release.fallback.previewBody', {
            newVersion: preview.preview.newVersion,
            source: preview.preview.source.version,
            from: fmt.date(preview.preview.newBusinessWindow.from),
          })}
        </Banner>
      ) : null}
    </ActionDialog>
  );
}

function DecideDialog({ approval, onClose }: { approval: Approval; onClose: () => void }) {
  const { t } = useTranslation('products');
  const { keyFor, release } = useIdempotencyKey();
  const [decision, setDecision] = useState<'APPROVE' | 'REJECT' | null>('APPROVE');
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = useDecideFallback();
  const fallbackId = approval.request.objectRef.id;

  const submit = async () => {
    setTried(true);
    if (!decision || (decision === 'REJECT' && !reason.trim())) return;
    const request = { fallbackId, decision, reason: reason.trim() };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t(`release.fallback.done.${decision}`));
      onClose();
    } catch {
      // Maker is not checker, authority, hash mismatch: shown in place.
    }
  };

  return (
    <ActionDialog
      title={t('release.fallback.decideTitle')}
      lead={t('release.fallback.decideLead', {
        maker: approval.request.maker.id,
        reason: approval.request.reason ?? '—',
      })}
      submitLabel={t(`release.fallback.submit.${decision ?? 'APPROVE'}`)}
      failedTitle={t('release.fallback.decideFailed')}
      tone={decision === 'REJECT' ? 'danger' : 'brand'}
      isBusy={mutation.isPending}
      error={null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('release.fallback.decideFailed')} />
      ) : null}
      <AuthorityNote approval={approval} />
      <Select
        label={t('release.review.decision')}
        isRequired
        options={[
          { id: 'APPROVE', label: t('release.fallback.decisions.APPROVE') },
          { id: 'REJECT', label: t('release.fallback.decisions.REJECT') },
        ]}
        value={decision}
        onChange={(v) => {
          setDecision(v as 'APPROVE' | 'REJECT' | null);
        }}
      />
      <TextField
        label={t('release.fallback.decisionReason')}
        value={reason}
        onChange={setReason}
        {...(tried && decision === 'REJECT' && !reason.trim()
          ? { errorMessage: t('release.fallback.decisionReasonRequired') }
          : {})}
      />
    </ActionDialog>
  );
}

/** Emergency fall-back: request one (dry-run preview first) and decide the pending ones. */
export function FallbackTab() {
  const { t } = useTranslation('products');
  const query = usePfcApprovals(fallbackApprovalType);
  const [requesting, setRequesting] = useState(false);
  const [open, setOpen] = useState<Approval | null>(null);
  const columns = useMemo<DataColumn<Approval>[]>(
    () => [
      identifierColumn<Approval>(
        'id',
        t('release.fallback.id'),
        (a) => a.request.objectRef.id.slice(0, 8),
        {
          size: 110,
        },
      ),
      textColumn<Approval>(
        'reason',
        t('release.fallback.reasonCol'),
        (a) => a.request.reason ?? '—',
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
          {t('release.fallback.decide')}
        </Button>
      )),
    ],
    [t],
  );
  return (
    <div className={styles.stack}>
      <p className={styles.muted}>{t('release.fallback.lead')}</p>
      <div className={styles.actions}>
        <Button
          variant="danger"
          onPress={() => {
            setRequesting(true);
          }}
        >
          {t('release.fallback.request')}
        </Button>
      </div>
      <QueryView query={query}>
        {(items) => (
          <SimpleTable<Approval>
            aria-label={t('release.fallback.label')}
            columns={columns}
            data={items}
            getRowId={(a) => a.request.requestId}
            getRowLabel={(a) => a.request.reason ?? a.request.requestId}
            emptyState={
              <EmptyState
                kind="first-use"
                headingLevel={3}
                headline={t('release.fallback.emptyTitle')}
                description={t('release.fallback.emptyBody')}
              />
            }
          />
        )}
      </QueryView>
      {requesting ? (
        <RequestDialog
          onClose={() => {
            setRequesting(false);
          }}
        />
      ) : null}
      {open ? (
        <DecideDialog
          approval={open}
          onClose={() => {
            setOpen(null);
          }}
        />
      ) : null}
    </div>
  );
}
