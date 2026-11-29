import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Button, EmptyState, Select } from '../../../design-system';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import styles from '../../staff/staff.module.css';
import { useCertificates } from './api';
import { CertificateCard, RequestCertificateDialog } from './CertificateCard';

const statuses = ['REQUESTED', 'ASSEMBLED', 'ISSUED'] as const;

/** Worklist of claims-history certificates (clm.Certificate.list), newest first. */
export function CertificatesPage() {
  const { t } = useTranslation('claims');
  const [status, setStatus] = useState<string | null>(null);
  const [requesting, setRequesting] = useState(false);
  const query = useCertificates(status ? { status } : {});

  return (
    <div className={styles.page}>
      <PageHeader
        overline={t('mtpl.page.overline')}
        title={t('mtpl.page.title')}
        actions={
          <Button
            onPress={() => {
              setRequesting(true);
            }}
          >
            {t('mtpl.cert.request')}
          </Button>
        }
      />
      <Section title={t('mtpl.page.list')} meta={t('mtpl.page.meta')}>
        <div className={styles.stack}>
          <Select
            label={t('mtpl.page.statusFilter')}
            options={[
              { id: 'ALL', label: t('mtpl.page.allStatuses') },
              ...statuses.map((s) => ({ id: s, label: t(`mtpl.cert.status.${s}`) })),
            ]}
            value={status ?? 'ALL'}
            onChange={(v) => {
              setStatus(v && v !== 'ALL' ? v : null);
            }}
          />
          <QueryView query={query}>
            {(data) =>
              (data.items ?? []).length === 0 ? (
                <EmptyState
                  kind="first-use"
                  headingLevel={3}
                  illustration={<></>}
                  headline={t('mtpl.cert.emptyTitle')}
                  description={t('mtpl.page.emptyBody')}
                />
              ) : (
                <div className={styles.stack}>
                  {(data.items ?? []).map((c) => (
                    <CertificateCard key={c.certificateId} certificate={c} showRequester canAct />
                  ))}
                </div>
              )
            }
          </QueryView>
        </div>
      </Section>
      {requesting ? (
        <RequestCertificateDialog
          onClose={() => {
            setRequesting(false);
          }}
        />
      ) : null}
    </div>
  );
}
