import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import type { ClaimView } from '../../../api/types';
import { Button, EmptyState } from '../../../design-system';
import { Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import styles from '../../staff/staff.module.css';
import { useCertificates, useStatutoryOffers } from './api';
import { CertificateCard, RequestCertificateDialog } from './CertificateCard';
import { OfferTimeline } from './OfferTimeline';
import { useNow } from './useNow';

/** The MTPL tab of the claim file: statutory offer timeline per third-party exposure, and the insured's certificates. */
export function MtplTab({ claim, now: fixedNow }: { claim: ClaimView; now?: number }) {
  const { t } = useTranslation('claims');
  const now = useNow(fixedNow);
  const claimId = claim.summary.claimId;
  const offers = useStatutoryOffers(claimId);
  const certificates = useCertificates({ party: claim.summary.insuredPartyId });
  const [requesting, setRequesting] = useState(false);
  const third = claim.exposures.filter(
    (e) => e.kind === 'MTPL_PD' || e.kind === 'MTPL_BI' || (e.statutoryClocks ?? []).length > 0,
  );

  return (
    <div className={styles.stack}>
      <Section title={t('mtpl.offers.title')} meta={t('mtpl.offers.meta')} count={third.length}>
        {third.length === 0 ? (
          <EmptyState
            kind="first-use"
            headingLevel={3}
            illustration={<></>}
            headline={t('mtpl.offers.emptyTitle')}
            description={t('mtpl.offers.emptyBody')}
          />
        ) : (
          <QueryView query={offers}>
            {(data) => (
              <div className={styles.stack}>
                {third.map((e) => (
                  <OfferTimeline
                    key={e.exposureId}
                    claim={claim}
                    exposure={e}
                    offers={data.items ?? []}
                    now={now}
                    canAct
                  />
                ))}
              </div>
            )}
          </QueryView>
        )}
      </Section>
      <Section
        title={t('mtpl.cert.title')}
        meta={t('mtpl.cert.meta')}
        actions={
          <Button
            size="sm"
            onPress={() => {
              setRequesting(true);
            }}
          >
            {t('mtpl.cert.request')}
          </Button>
        }
      >
        <QueryView query={certificates}>
          {(data) =>
            (data.items ?? []).length === 0 ? (
              <EmptyState
                kind="first-use"
                headingLevel={3}
                illustration={<></>}
                headline={t('mtpl.cert.emptyTitle')}
                description={t('mtpl.cert.emptyBody')}
              />
            ) : (
              <div className={styles.stack}>
                {(data.items ?? []).map((c) => (
                  <CertificateCard key={c.certificateId} certificate={c} canAct />
                ))}
              </div>
            )
          }
        </QueryView>
      </Section>
      {requesting ? (
        <RequestCertificateDialog
          partyId={claim.summary.insuredPartyId}
          policyNumber={claim.summary.policyNumber}
          onClose={() => {
            setRequesting(false);
          }}
        />
      ) : null}
    </div>
  );
}
