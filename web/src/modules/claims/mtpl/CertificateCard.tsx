import { parseDate } from '@internationalized/date';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  DatePicker,
  Select,
  StatusPill,
  announce,
  identifierColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { PartySearchPanel } from '../../party/PartySearchPanel';
import { PartyName } from '../../reinsurance/PartyName';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { SimpleTable } from '../../staff/SimpleTable';
import { useFormat } from '../../staff/useFormat';
import { ActionDialog } from '../ActionDialog';
import {
  useAssembleCertificate,
  useIssueCertificate,
  useRequestCertificate,
  type CertificateClaimLine,
  type CertificateView,
} from './api';
import { isConfirmedLegalStatus } from './clock';
import { LegalStatusPill } from './OfferTimeline';
import styles from './mtpl.module.css';

const statusSemantic = { REQUESTED: 'info', ASSEMBLED: 'warning', ISSUED: 'success' } as const;

/** clm.Certificate.request for a fixed party (a claim's insured) or, without one, a party picked from PTY. */
export function RequestCertificateDialog({
  partyId,
  policyNumber,
  onClose,
}: {
  partyId?: string;
  policyNumber?: string;
  onClose: () => void;
}) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useRequestCertificate();
  const [picked, setPicked] = useState<{ id: string; name: string } | null>(null);
  const [scope, setScope] = useState<'all' | 'policy'>('all');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [tried, setTried] = useState(false);
  const requester = partyId ?? picked?.id ?? null;

  const submit = async () => {
    setTried(true);
    if (!requester) return;
    const request = {
      requesterPartyId: requester,
      ...(scope === 'policy' && policyNumber ? { policyNumbers: [policyNumber] } : {}),
      ...(from ? { periodFrom: from } : {}),
      ...(to ? { periodTo: to } : {}),
    };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('mtpl.cert.requested'));
      onClose();
    } catch {
      // The refusal (period beyond the look-back, bad requester) is shown in the dialog.
    }
  };

  return (
    <ActionDialog
      title={t('mtpl.cert.requestTitle')}
      lead={t('mtpl.cert.requestLead')}
      submitLabel={t('mtpl.cert.requestSubmit')}
      failedTitle={t('mtpl.cert.requestFailed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      {partyId ? null : picked ? (
        <p>
          <span>{picked.name}</span>{' '}
          <Button
            variant="secondary"
            size="sm"
            onPress={() => {
              setPicked(null);
            }}
          >
            {t('mtpl.cert.change')}
          </Button>
        </p>
      ) : (
        <PartySearchPanel
          pickOnClick
          label={t('mtpl.cert.search')}
          onOpen={(party) => {
            setPicked({ id: party.partyId, name: party.displayName });
          }}
        />
      )}
      {tried && !requester ? <p role="alert">{t('mtpl.cert.errors.requester')}</p> : null}
      {policyNumber ? (
        <Select
          label={t('mtpl.cert.scope')}
          options={[
            { id: 'all', label: t('mtpl.cert.scopeAll') },
            { id: 'policy', label: t('mtpl.cert.scopePolicy', { number: policyNumber }) },
          ]}
          value={scope}
          onChange={(v) => {
            setScope(v === 'policy' ? 'policy' : 'all');
          }}
        />
      ) : null}
      <DatePicker
        label={t('mtpl.cert.from')}
        value={from ? parseDate(from) : null}
        onChange={(v) => {
          setFrom(v ? v.toString() : '');
        }}
      />
      <DatePicker
        label={t('mtpl.cert.to')}
        value={to ? parseDate(to) : null}
        onChange={(v) => {
          setTo(v ? v.toString() : '');
        }}
      />
    </ActionDialog>
  );
}

function IssueCertificateDialog({
  certificate,
  onClose,
}: {
  certificate: CertificateView;
  onClose: () => void;
}) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useIssueCertificate();
  const [language, setLanguage] = useState<'el' | 'en'>('el');
  const submit = async () => {
    const request = { certificateId: certificate.certificateId, language };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('mtpl.cert.issued'));
      onClose();
    } catch {
      // Shown in the dialog (an unconfirmed look-back is refused in Production).
    }
  };
  return (
    <ActionDialog
      title={t('mtpl.cert.issueTitle')}
      lead={t('mtpl.cert.issueLead', { count: certificate.claims.length })}
      submitLabel={t('mtpl.cert.issueSubmit')}
      failedTitle={t('mtpl.cert.issueFailed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <Select
        label={t('mtpl.issue.language')}
        options={[
          { id: 'el', label: 'Ελληνικά' },
          { id: 'en', label: 'English' },
        ]}
        value={language}
        onChange={(v) => {
          setLanguage(v === 'en' ? 'en' : 'el');
        }}
      />
    </ActionDialog>
  );
}

/** One claims-history certificate: status, look-back and its legal status, the claim lines, assemble and issue. */
export function CertificateCard({
  certificate,
  showRequester,
  canAct,
}: {
  certificate: CertificateView;
  showRequester?: boolean;
  canAct: boolean;
}) {
  const { t } = useTranslation('claims');
  const fmt = useFormat();
  const { keyFor, release } = useIdempotencyKey();
  const assemble = useAssembleCertificate();
  const [issuing, setIssuing] = useState(false);
  const columns = useMemo<DataColumn<CertificateClaimLine>[]>(
    () => [
      identifierColumn<CertificateClaimLine>(
        'claim',
        t('mtpl.cert.columns.claim'),
        (l) => l.claimNumber,
      ),
      identifierColumn<CertificateClaimLine>(
        'policy',
        t('mtpl.cert.columns.policy'),
        (l) => l.policyNumber,
      ),
      textColumn<CertificateClaimLine>('loss', t('mtpl.cert.columns.loss'), (l) =>
        fmt.date(l.lossDate),
      ),
      textColumn<CertificateClaimLine>('cause', t('mtpl.cert.columns.cause'), (l) =>
        t(`codes.lossCause.${l.lossCause}`, { defaultValue: l.lossCause }),
      ),
      textColumn<CertificateClaimLine>('status', t('mtpl.cert.columns.status'), (l) =>
        l.outcome ? `${l.status} · ${l.outcome}` : l.status,
      ),
    ],
    [t, fmt],
  );
  const issued = certificate.status === 'ISSUED';
  const assembled = certificate.status === 'ASSEMBLED';
  const doAssemble = () => {
    const request = { certificateId: certificate.certificateId };
    assemble.mutate(
      { request, key: keyFor({ ...request, v: certificate.recordVersion }) },
      {
        onSuccess: () => {
          release();
          announce(t('mtpl.cert.assembled'));
        },
      },
    );
  };

  return (
    <section
      className={styles.card}
      aria-label={t('mtpl.cert.cardLabel', { number: certificate.certificateNumber ?? '' })}
      data-testid={`certificate-${certificate.certificateId}`}
    >
      <div className={styles.cardHead}>
        <h3 className={styles.cardTitle}>
          {certificate.certificateNumber ? (
            <span className={styles.mono}>{certificate.certificateNumber}</span>
          ) : (
            <span>{t('mtpl.cert.unnumbered')}</span>
          )}
          <StatusPill
            semantic={statusSemantic[certificate.status]}
            text={t(`mtpl.cert.status.${certificate.status}`)}
            announceChanges={false}
          />
          <LegalStatusPill status={certificate.legalStatus} />
        </h3>
        {canAct && !issued ? (
          <div>
            <Button
              size="sm"
              variant={assembled ? 'secondary' : 'primary'}
              isLoading={assemble.isPending}
              onPress={doAssemble}
            >
              {assembled ? t('mtpl.cert.reassemble') : t('mtpl.cert.assemble')}
            </Button>{' '}
            {assembled ? (
              <Button
                size="sm"
                onPress={() => {
                  setIssuing(true);
                }}
              >
                {t('mtpl.cert.issue')}
              </Button>
            ) : null}
          </div>
        ) : null}
      </div>
      <p className={styles.stepMeta}>
        {showRequester ? (
          <>
            <PartyName partyId={certificate.requesterPartyId} />
            {' · '}
          </>
        ) : null}
        {t('mtpl.cert.period', {
          from: fmt.date(certificate.periodFrom),
          to: fmt.date(certificate.periodTo),
          years: certificate.lookbackYears,
        })}
        {' · '}
        {certificate.policyNumbers.length > 0
          ? certificate.policyNumbers.join(', ')
          : t('mtpl.cert.allPolicies')}
        {issued
          ? ` · ${t('mtpl.cert.issuedAt', { when: fmt.dateTime(certificate.issuedAt) })}`
          : ''}
      </p>
      {!isConfirmedLegalStatus(certificate.legalStatus) && !issued ? (
        <Banner variant="warning" title={t('mtpl.cert.unverifiedTitle')} live="none">
          {t('mtpl.cert.unverifiedBody', { years: certificate.lookbackYears })}
        </Banner>
      ) : null}
      {certificate.status === 'REQUESTED' ? (
        <p className="ds-caption">{t('mtpl.cert.notAssembled')}</p>
      ) : (
        <div className={styles.lines}>
          <SimpleTable<CertificateClaimLine>
            aria-label={t('mtpl.cert.lines')}
            columns={columns}
            data={certificate.claims}
            getRowId={(l) => l.claimNumber}
            emptyState={<p className="ds-caption">{t('mtpl.cert.noClaims')}</p>}
          />
        </div>
      )}
      {assemble.isError ? (
        <ProblemBanner error={assemble.error} title={t('mtpl.cert.assembleFailed')} />
      ) : null}
      {issuing ? (
        <IssueCertificateDialog
          certificate={certificate}
          onClose={() => {
            setIssuing(false);
          }}
        />
      ) : null}
    </section>
  );
}
