import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { Banner, Button, StatusPill } from '../../../design-system';
import { useDevSession } from '../../../dev-auth/devAuth';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import staff from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import styles from '../submissions/Submissions.module.css';
import { sameActor, useReturn, useReturnLines, type AnnualReturnView } from './api';
import { ReturnActionDialog, type ReturnAction } from './ReturnActionDialog';
import {
  LegalStatusPill,
  ReturnApprovalPill,
  ReturnOverduePill,
  ReturnStatusPill,
} from './StatusPills';

const dash = (v?: string | null) => v ?? '—';

/** One annual return: lifecycle actions, findings, file metadata, filing and receipt, and the history. */
export function ReturnPage() {
  const { t } = useTranslation('compliance');
  const { id = '' } = useParams();
  const query = useReturn(id);
  const [action, setAction] = useState<ReturnAction | null>(null);
  return (
    <div className={staff.page}>
      <QueryView query={query} notFoundMessage={t('returns.notFound')}>
        {(r) => <Detail r={r} action={action} setAction={setAction} />}
      </QueryView>
    </div>
  );
}

function Actions({ r, setAction }: { r: AnnualReturnView; setAction: (a: ReturnAction) => void }) {
  const { t } = useTranslation('compliance');
  const session = useDevSession();
  const actorKey = session?.user.actorKey ?? '';
  const four = sameActor(actorKey, r.preparedBy) || sameActor(actorKey, r.requestedBy);
  const btn = (a: ReturnAction, variant: 'primary' | 'secondary' = 'secondary') => (
    <Button
      key={a}
      variant={variant}
      onPress={() => {
        setAction(a);
      }}
    >
      {t(`returns.actions.${a}.button`)}
    </Button>
  );
  const blocked = r.blockingCount > 0;
  return (
    <div className={styles.actions}>
      {r.status === 'DRAFT' ? btn('validate') : null}
      {r.status === 'DRAFT' && !blocked ? btn('request', 'primary') : null}
      {r.status === 'READY' && r.approvalStatus === 'PENDING' && !four ? (
        <>
          {btn('approve', 'primary')}
          {btn('reject')}
        </>
      ) : null}
      {r.status === 'READY' && r.approvalStatus === 'PENDING' && four ? (
        <p className="ds-caption">{t('returns.fourEyes')}</p>
      ) : null}
      {r.status === 'READY' && r.approvalStatus === 'APPROVED' ? btn('submit', 'primary') : null}
      {r.status === 'SUBMITTED' ? btn('receipt', 'primary') : null}
      {r.status === 'ACKNOWLEDGED' || r.status === 'REJECTED' ? btn('amend') : null}
    </div>
  );
}

function LinesSection({ id }: { id: string }) {
  const { t } = useTranslation('compliance');
  const [open, setOpen] = useState(false);
  const lines = useReturnLines(id, open);
  return (
    <Section title={t('returns.lines.title')} family="neutral">
      {open ? (
        <QueryView query={lines}>
          {(page) =>
            page.items.length === 0 ? (
              <p className="ds-caption">{t('returns.lines.empty')}</p>
            ) : (
              <ul className={styles.list} aria-label={t('returns.lines.title')}>
                {page.items.map((l) => (
                  <li key={l.lineNo} className={styles.evidenceMain}>
                    <span>
                      <span className="ds-mono">{l.policyNumber}</span> · {dash(l.holderName)}
                    </span>
                    <span className="ds-caption">
                      {[
                        `#${String(l.lineNo)}`,
                        l.holderAfmMasked,
                        l.insuredCapital && l.currency
                          ? `${l.insuredCapital} ${l.currency}`
                          : undefined,
                        [l.street, l.streetNumber, l.postcode, l.municipality]
                          .filter(Boolean)
                          .join(' '),
                      ]
                        .filter(Boolean)
                        .join(' · ')}
                    </span>
                  </li>
                ))}
              </ul>
            )
          }
        </QueryView>
      ) : (
        <>
          <p className={staff.muted}>{t('returns.lines.lead')}</p>
          <div className={styles.actions}>
            <Button
              variant="secondary"
              onPress={() => {
                setOpen(true);
              }}
            >
              {t('returns.lines.show')}
            </Button>
          </div>
        </>
      )}
    </Section>
  );
}

function Detail({
  r,
  action,
  setAction,
}: {
  r: AnnualReturnView;
  action: ReturnAction | null;
  setAction: (a: ReturnAction | null) => void;
}) {
  const { t } = useTranslation('compliance');
  const fmt = useFormat();
  const hasFiling = Boolean(r.filingReference ?? r.receiptOutcome);
  return (
    <>
      <PageHeader
        overline={t('returns.overline')}
        title={t('returns.detailTitle', { type: r.returnType, period: r.referencePeriod })}
        recordId={r.number}
        subtitle={
          <>
            <ReturnStatusPill status={r.status} />
            {r.overdue ? <ReturnOverduePill /> : null}
            <LegalStatusPill status={r.rulesLegalStatus} />
          </>
        }
        actions={
          <LinkButton variant="secondary" to="/compliance/returns">
            {t('returns.back')}
          </LinkButton>
        }
        facts={[
          { id: 'period', label: t('returns.columns.period'), value: r.referencePeriod },
          { id: 'records', label: t('returns.columns.records'), value: String(r.recordCount) },
          {
            id: 'due',
            label: t('returns.columns.due'),
            value: r.dueDate ? fmt.date(r.dueDate) : '—',
          },
          { id: 'version', label: t('returns.version'), value: String(r.version) },
        ]}
      />
      {r.overdue ? (
        <Banner variant="danger" live="none" title={t('returns.overdueTitle')}>
          {t('returns.overdueBody')}
        </Banner>
      ) : null}
      {r.rulesLegalStatus !== 'Settled' ? (
        <Banner variant="warning" live="none" title={t('returns.unverifiedTitle')}>
          {t('returns.unverifiedBody')}
        </Banner>
      ) : null}
      {r.blockingCount > 0 ? (
        <Banner variant="danger" live="none" title={t('returns.blockingTitle')}>
          {t('returns.blockingBody', { count: r.blockingCount })}
        </Banner>
      ) : null}
      <Section
        title={t('returns.lifecycle')}
        family="brand"
        meta={<ReturnApprovalPill status={r.approvalStatus} />}
      >
        <div className={styles.stack}>
          <dl className={styles.grid}>
            <div>
              <dt>{t('returns.preparedBy')}</dt>
              <dd>{dash(r.preparedBy)}</dd>
            </div>
            <div>
              <dt>{t('returns.requestedBy')}</dt>
              <dd>{dash(r.requestedBy)}</dd>
            </div>
            <div>
              <dt>{t('returns.approvedBy')}</dt>
              <dd>{dash(r.approvedBy)}</dd>
            </div>
            <div>
              <dt>{t('returns.rulesVersion')}</dt>
              <dd className="ds-mono">{dash(r.rulesVersion)}</dd>
            </div>
            {r.amendedFromId ? (
              <div>
                <dt>{t('returns.amends')}</dt>
                <dd>
                  <LinkButton to={`/compliance/returns/${r.amendedFromId}`}>
                    {r.amendedFromId}
                  </LinkButton>
                </dd>
              </div>
            ) : null}
            {r.submissionId ? (
              <div>
                <dt>{t('returns.submission')}</dt>
                <dd>
                  <LinkButton to={`/compliance/submissions/${r.submissionId}`}>
                    {r.submissionId}
                  </LinkButton>
                </dd>
              </div>
            ) : null}
            {r.note ? (
              <div>
                <dt>{t('returns.note')}</dt>
                <dd>{r.note}</dd>
              </div>
            ) : null}
          </dl>
          <Actions r={r} setAction={setAction} />
        </div>
      </Section>
      <Section title={t('returns.file.title')} family="info">
        {r.file ? (
          <dl className={styles.grid}>
            <div>
              <dt>{t('returns.file.name')}</dt>
              <dd className="ds-mono">{r.file.name}</dd>
            </div>
            <div>
              <dt>{t('returns.file.hash')}</dt>
              <dd className="ds-mono">{r.file.hash}</dd>
            </div>
            <div>
              <dt>{t('returns.file.records')}</dt>
              <dd>{r.file.recordCount}</dd>
            </div>
            {(r.controlTotals ?? []).map((c) => (
              <div key={c.name}>
                <dt>{c.name}</dt>
                <dd className="ds-mono">{c.value}</dd>
              </div>
            ))}
          </dl>
        ) : (
          <p className="ds-caption">{t('returns.file.empty')}</p>
        )}
        <p className="ds-caption">{t('returns.file.noDownload')}</p>
      </Section>
      <Section
        title={t('returns.findings.title')}
        family={r.blockingCount > 0 ? 'danger' : 'success'}
        count={r.findings.length}
      >
        {r.findings.length === 0 ? (
          <p className="ds-caption">{t('returns.findings.empty')}</p>
        ) : (
          <ul className={styles.list} aria-label={t('returns.findings.title')}>
            {r.findings.map((f, i) => (
              <li
                key={`${f.code}-${String(f.lineNo ?? 0)}-${String(i)}`}
                className={styles.evidence}
              >
                <div className={styles.evidenceMain}>
                  <span>
                    <span className="ds-mono">{f.code}</span> · {f.message}
                  </span>
                  <span className="ds-caption">
                    {[f.lineNo ? t('returns.findings.line', { line: f.lineNo }) : null, f.field]
                      .filter(Boolean)
                      .join(' · ')}
                  </span>
                </div>
                <StatusPill
                  semantic={f.severity === 'BLOCKING' ? 'error' : 'warning'}
                  text={t(`returns.findings.severity.${f.severity}`)}
                />
              </li>
            ))}
          </ul>
        )}
      </Section>
      {r.recordCount > 0 ? <LinesSection id={r.returnId} /> : null}
      <Section title={t('returns.filing.title')} family="success">
        {hasFiling ? (
          <dl className={styles.grid}>
            <div>
              <dt>{t('returns.filing.channel')}</dt>
              <dd>{dash(r.filingChannel)}</dd>
            </div>
            <div>
              <dt>{t('returns.filing.reference')}</dt>
              <dd className="ds-mono">{dash(r.filingReference)}</dd>
            </div>
            <div>
              <dt>{t('returns.filing.filedAt')}</dt>
              <dd>{r.filedAt ? fmt.dateTime(r.filedAt) : '—'}</dd>
            </div>
            <div>
              <dt>{t('returns.filing.filer')}</dt>
              <dd>{dash(r.filer)}</dd>
            </div>
            <div>
              <dt>{t('returns.receipt.outcome')}</dt>
              <dd>
                {r.receiptOutcome
                  ? t(`returns.status.${r.receiptOutcome}`, { defaultValue: r.receiptOutcome })
                  : '—'}
              </dd>
            </div>
            <div>
              <dt>{t('returns.receipt.reference')}</dt>
              <dd className="ds-mono">{dash(r.receiptReference)}</dd>
            </div>
            <div>
              <dt>{t('returns.receipt.at')}</dt>
              <dd>{r.receiptAt ? fmt.dateTime(r.receiptAt) : '—'}</dd>
            </div>
            {r.receiptNote ? (
              <div>
                <dt>{t('returns.receipt.note')}</dt>
                <dd>{r.receiptNote}</dd>
              </div>
            ) : null}
          </dl>
        ) : (
          <p className="ds-caption">{t('returns.filing.empty')}</p>
        )}
      </Section>
      <Section title={t('returns.history.title')} family="neutral" count={r.history.length}>
        <ol className={styles.history} aria-label={t('returns.history.title')}>
          {r.history.map((h, i) => (
            <li key={`${h.at}-${String(i)}`} className={styles.event}>
              <span className={styles.dot} data-kind={h.kind} aria-hidden="true" />
              <div className={styles.eventBody}>
                <span>
                  {h.kind === 'TRANSITION'
                    ? t('returns.history.transition', {
                        from: h.fromStatus
                          ? t(`returns.status.${h.fromStatus}`, { defaultValue: h.fromStatus })
                          : '—',
                        to: h.toStatus
                          ? t(`returns.status.${h.toStatus}`, { defaultValue: h.toStatus })
                          : '—',
                      })
                    : t('returns.history.comment')}
                </span>
                {h.text ? <span>{h.text}</span> : null}
                <span className={styles.eventMeta}>
                  {h.actor} · {fmt.dateTime(h.at)}
                </span>
              </div>
            </li>
          ))}
        </ol>
      </Section>
      {action ? (
        <ReturnActionDialog
          action={action}
          value={r}
          onClose={() => {
            setAction(null);
          }}
        />
      ) : null}
    </>
  );
}
