import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams, useSearchParams } from 'react-router';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  KeyValueList,
  StatusPill,
  announce,
  moneyColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { readSession } from '../../../dev-auth/devAuth';
import { useReturn, useReturnCommand } from './api';
import { AdjustmentDialog, FilingDialog, PaymentDialog, TransitionDialog } from './ReturnDialogs';
import { LegalBanner, LegalStatusPill, ReconciliationPill, ReturnStagePill } from './ReturnParts';
import {
  codeOf,
  detailPath,
  stageOf,
  type ReturnAdjustment,
  type ReturnEnvelope,
  type ReturnKind,
  type ReturnView,
} from './types';

type DialogName = 'adjust' | 'SUBMIT' | 'APPROVE' | 'REJECT' | 'filing' | 'payment';

/** Downloads the generated return file exactly as the server produced it. */
function download(file: NonNullable<ReturnEnvelope['file']>) {
  if (file.content == null) return;
  const url = URL.createObjectURL(new Blob([file.content], { type: file.contentType }));
  const link = document.createElement('a');
  link.href = url;
  link.download = file.fileName;
  link.click();
  URL.revokeObjectURL(url);
}

/** One direct command (recalculate or generate file) with its problem in place. */
function DirectButton(props: {
  kind: ReturnKind;
  operation: 'recalculate' | 'generate-file';
  body: Record<string, unknown>;
  label: string;
  doneText: string;
  failedTitle: string;
  variant?: 'primary' | 'secondary';
  onDone: (response: ReturnEnvelope) => void;
}) {
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useReturnCommand(props.kind, props.operation);
  return (
    <>
      <Button
        variant={props.variant ?? 'secondary'}
        isLoading={mutation.isPending}
        onPress={() => {
          mutation.mutate(
            { body: props.body, key: keyFor(props.body) },
            {
              onSuccess: (response) => {
                release();
                announce(props.doneText);
                props.onDone(response);
              },
            },
          );
        }}
      >
        {props.label}
      </Button>
      {mutation.isError ? (
        <div className={styles.stack}>
          <ProblemBanner error={mutation.error} title={props.failedTitle} />
        </div>
      ) : null}
    </>
  );
}

function Actions({
  kind,
  r,
  hasFile,
  onChanged,
}: {
  kind: ReturnKind;
  r: ReturnView;
  hasFile: boolean;
  onChanged: (response?: ReturnEnvelope) => void;
}) {
  const { t } = useTranslation('finance');
  const navigate = useNavigate();
  const [dialog, setDialog] = useState<DialogName | null>(null);
  const stage = stageOf(r);
  const superseded = Boolean(r.supersededByReturnId);
  // Four-eyes: whoever prepared, adjusted or submitted cannot decide. The server decides; this only warns, so its refusal shows in place.
  const me = readSession()?.user;
  const mine = (who: string | null | undefined): boolean =>
    Boolean(who) && (who === me?.id || who === me?.actorKey);
  const maker =
    mine(r.createdBy) ||
    mine(r.submittedBy) ||
    (r.adjustments ?? []).some((a) => mine(a.createdBy));
  const close = () => {
    setDialog(null);
  };
  const done = (response: ReturnEnvelope) => {
    setDialog(null);
    onChanged(response);
  };
  const common = { kind, returnId: r.returnId, onClose: close, onDone: done };
  const recalcBody =
    kind === 'tax'
      ? { period: r.period, taxCode: codeOf(r) }
      : { period: r.period, levyType: codeOf(r) };

  if (superseded) {
    return (
      <div className={styles.stack}>
        <Banner variant="info" live="none" title={t('returns.actions.supersededTitle')}>
          {t('returns.actions.supersededBody')}
        </Banner>
        <div className={styles.actions}>
          <LinkButton variant="secondary" to={detailPath(kind, r.supersededByReturnId ?? '')}>
            {t('returns.actions.openCurrent')}
          </LinkButton>
        </div>
      </div>
    );
  }

  return (
    <div className={styles.stack}>
      {stage === 'SUBMITTED' && maker ? (
        <Banner variant="info" live="none" title={t('returns.actions.makerTitle')}>
          {t('returns.actions.makerBody')}
        </Banner>
      ) : null}
      {stage === 'FILED' || stage === 'PAID' ? (
        <Banner variant="info" live="none" title={t('returns.actions.lockedTitle')}>
          {t('returns.actions.lockedBody')}
        </Banner>
      ) : null}
      <div className={styles.actions}>
        {stage === 'DRAFT' ? (
          <>
            <Button
              variant="primary"
              onPress={() => {
                setDialog('SUBMIT');
              }}
            >
              {t('returns.actions.submit')}
            </Button>
            <Button
              variant="secondary"
              onPress={() => {
                setDialog('adjust');
              }}
            >
              {t('returns.actions.adjust')}
            </Button>
          </>
        ) : null}
        {stage === 'SUBMITTED' ? (
          <>
            <Button
              variant="primary"
              onPress={() => {
                setDialog('APPROVE');
              }}
            >
              {t('returns.actions.approve')}
            </Button>
            <Button
              variant="danger"
              onPress={() => {
                setDialog('REJECT');
              }}
            >
              {t('returns.actions.reject')}
            </Button>
          </>
        ) : null}
        {stage === 'REVIEWED' ? (
          <>
            <DirectButton
              kind={kind}
              operation="generate-file"
              body={{ returnId: r.returnId }}
              label={t('returns.actions.generateFile')}
              doneText={t('returns.actions.fileDone')}
              failedTitle={t('returns.actions.fileFailed')}
              variant={hasFile ? 'secondary' : 'primary'}
              onDone={onChanged}
            />
            <Button
              variant={hasFile ? 'primary' : 'secondary'}
              onPress={() => {
                setDialog('filing');
              }}
            >
              {t('returns.actions.recordFiling')}
            </Button>
          </>
        ) : null}
        {stage === 'FILED' ? (
          <Button
            variant="primary"
            isDisabled={Boolean(r.disbursementId)}
            onPress={() => {
              setDialog('payment');
            }}
          >
            {t('returns.actions.requestPayment')}
          </Button>
        ) : null}
        {stage !== 'SUBMITTED' ? (
          <DirectButton
            kind={kind}
            operation="recalculate"
            body={recalcBody}
            label={
              stage === 'FILED' || stage === 'REVIEWED' || stage === 'PAID'
                ? t('returns.actions.amend')
                : t('returns.actions.recalculate')
            }
            doneText={t('returns.recalculate.done', { period: r.period })}
            failedTitle={t('returns.recalculate.failed')}
            onDone={(response) => {
              if (response.return.returnId !== r.returnId) {
                void navigate(detailPath(kind, response.return.returnId));
              } else {
                onChanged(response);
              }
            }}
          />
        ) : null}
      </div>
      {dialog === 'adjust' ? <AdjustmentDialog {...common} /> : null}
      {dialog === 'SUBMIT' || dialog === 'APPROVE' || dialog === 'REJECT' ? (
        <TransitionDialog {...common} action={dialog} />
      ) : null}
      {dialog === 'filing' ? <FilingDialog {...common} /> : null}
      {dialog === 'payment' ? <PaymentDialog {...common} /> : null}
    </div>
  );
}

function Details({
  kind,
  data,
  reload,
}: {
  kind: ReturnKind;
  data: ReturnEnvelope;
  reload: () => void;
}) {
  const { t } = useTranslation('finance');
  const fmt = useFormat();
  const [generated, setGenerated] = useState<ReturnEnvelope['file']>(null);
  const r = data.return;
  const file = data.file ?? generated;
  const currency = r.currency.trim();
  const money = (amount: string) => fmt.money({ amount, currency });
  const adjustments = r.adjustments ?? [];
  const columns: DataColumn<ReturnAdjustment>[] = [
    moneyColumn<ReturnAdjustment>('amount', t('returns.adjust.amount'), (a) => a.amount, {
      currency,
    }),
    textColumn<ReturnAdjustment>('reason', t('returns.adjust.reason'), (a) => a.reason, {
      size: 320,
    }),
    textColumn<ReturnAdjustment>(
      'evidence',
      t('returns.adjust.evidence'),
      (a) => a.evidenceRef ?? '',
      {
        size: 140,
      },
    ),
    textColumn<ReturnAdjustment>(
      'explains',
      t('returns.adjust.explainsShort'),
      (a) => (a.explainsReconciliation ? t('returns.yes') : t('returns.no')),
      { size: 120 },
    ),
    textColumn<ReturnAdjustment>('by', t('returns.createdBy'), (a) => a.createdBy, { size: 140 }),
  ];
  const paymentStatus = data.paymentStatus ?? r.paymentStatus ?? null;
  return (
    <div className={styles.stack}>
      <PageHeader
        overline={t(`returns.kindOverline.${kind}`)}
        title={t(`returns.detailTitle.${kind}`, { code: codeOf(r), period: r.period })}
        recordId={`v${String(r.versionNo)}`}
        subtitle={
          <>
            <ReturnStagePill stage={stageOf(r)} />
            <LegalStatusPill legalStatus={r.legalStatus} />
            {r.provisional ? (
              <StatusPill
                semantic="warning"
                text={t('returns.legal.provisional')}
                announceChanges={false}
              />
            ) : null}
            <ReconciliationPill value={r.reconciliation} />
          </>
        }
        actions={
          <LinkButton variant="secondary" to="/finance/returns">
            {t('returns.backToList')}
          </LinkButton>
        }
      />
      <LegalBanner legalStatus={r.legalStatus} />
      {r.reconciliation === 'UNEXPLAINED' ? (
        <Banner variant="danger" live="none" title={t('returns.reconBanner.title')}>
          {t('returns.reconBanner.body', { difference: r.reconDifference ?? '—' })}
        </Banner>
      ) : null}
      <div className={styles.grid}>
        <Section family="brand" title={t('returns.figures')}>
          <KeyValueList
            aria-label={t('returns.figures')}
            items={[
              {
                id: 'ledger',
                label: t('returns.ledgerAmount'),
                value: money(r.ledgerAmount),
                kind: 'money',
              },
              {
                id: 'bil',
                label: t('returns.bilAmount'),
                value: money(r.bilAmount),
                kind: 'money',
              },
              {
                id: 'adj',
                label: t('returns.adjustmentsTotal'),
                value: money(r.adjustmentsTotal),
                kind: 'money',
              },
              {
                id: 'net',
                label: t('returns.netPayable'),
                value: money(r.netPayable),
                kind: 'money',
              },
              {
                id: 'entries',
                label: t('returns.entryCount'),
                value: r.entryCount == null ? null : String(r.entryCount),
              },
              {
                id: 'diff',
                label: t('returns.reconDifference'),
                value: r.reconDifference == null ? null : money(r.reconDifference),
                kind: 'money',
              },
              {
                id: 'explanation',
                label: t('returns.reconExplanation'),
                value: r.reconExplanation,
              },
            ]}
          />
        </Section>
        <Section family="teal" title={t('returns.workflow')}>
          <KeyValueList
            aria-label={t('returns.workflow')}
            items={[
              { id: 'createdBy', label: t('returns.createdBy'), value: r.createdBy },
              {
                id: 'submitted',
                label: t('returns.submittedBy'),
                value: r.submittedBy ? `${r.submittedBy} · ${fmt.dateTime(r.submittedAt)}` : null,
              },
              {
                id: 'reviewed',
                label: t('returns.reviewedBy'),
                value: r.reviewedBy ? `${r.reviewedBy} · ${fmt.dateTime(r.reviewedAt)}` : null,
              },
              {
                id: 'filed',
                label: t('returns.filedBy'),
                value: r.filedBy ? `${r.filedBy} · ${fmt.date(r.filedOn)}` : null,
              },
              {
                id: 'ref',
                label: t('returns.filingReference'),
                value: r.filingReference,
                kind: 'mono',
              },
              {
                id: 'payment',
                label: t('returns.paymentStatus'),
                value: paymentStatus,
                kind: 'mono',
              },
              {
                id: 'disbursement',
                label: t('returns.disbursement'),
                value: r.disbursementId,
                kind: 'mono',
              },
              { id: 'hash', label: t('returns.contentHash'), value: r.contentHash, kind: 'mono' },
              {
                id: 'amends',
                label: t('returns.amends'),
                value: r.supersedesReturnId ? (
                  <LinkButton to={detailPath(kind, r.supersedesReturnId)}>
                    {t('returns.openPrevious')}
                  </LinkButton>
                ) : null,
              },
            ]}
          />
        </Section>
      </div>
      <Section family="plum" title={t('returns.adjustments')} count={adjustments.length}>
        <SimpleTable<ReturnAdjustment>
          aria-label={t('returns.adjustments')}
          columns={columns}
          data={adjustments}
          getRowId={(a) => a.adjustmentId}
          emptyState={t('returns.adjustmentsEmpty')}
        />
      </Section>
      <Section family="info" title={t('returns.actions.title')}>
        <Actions
          kind={kind}
          r={r}
          hasFile={Boolean(file ?? r.fileName)}
          onChanged={(response) => {
            if (response?.file) setGenerated(response.file);
            reload();
          }}
        />
      </Section>
      {(file ?? r.fileName) ? (
        <Section family="brand" title={t('returns.file.title')}>
          <KeyValueList
            aria-label={t('returns.file.title')}
            items={[
              {
                id: 'name',
                label: t('returns.file.name'),
                value: file?.fileName ?? r.fileName,
                kind: 'mono',
              },
              {
                id: 'hash',
                label: t('returns.file.hash'),
                value: file?.fileHash ?? r.fileHash,
                kind: 'mono',
              },
            ]}
          />
          {file?.content != null ? (
            <div className={styles.stack}>
              <pre className="ds-mono" tabIndex={0} aria-label={t('returns.file.preview')}>
                {file.content}
              </pre>
              <div className={styles.actions}>
                <Button
                  variant="secondary"
                  onPress={() => {
                    download(file);
                  }}
                >
                  {t('returns.file.download')}
                </Button>
              </div>
            </div>
          ) : null}
        </Section>
      ) : null}
    </div>
  );
}

/** One tax or levy return version: figures, adjustments, the maker-checker workflow, file, filing and payment. */
export function ReturnDetailPage() {
  const { id = '' } = useParams();
  const [params] = useSearchParams();
  const kind: ReturnKind = params.get('kind') === 'levy' ? 'levy' : 'tax';
  const { t } = useTranslation('finance');
  const query = useReturn(kind, id);
  return (
    <QueryView query={query} notFoundMessage={t('returns.notFound')}>
      {(data) => (
        <Details
          kind={kind}
          data={data}
          reload={() => {
            void query.refetch();
          }}
        />
      )}
    </QueryView>
  );
}
