import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams, useSearchParams } from 'react-router';

import { Banner, Button, KeyValueList, type KeyValueItem } from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { periodPattern, useReconBreaks } from './api';
import { AcceptBreaksDialog, MatchBreakDialog } from './ReconDialogs';
import { BreakStatePill } from './ReconParts';

type DialogName = 'match' | 'accept';

/** One reconciliation break: source against ledger in the break's own currency, who decided it and why (fin.Reconciliation.breaks, match, fin.Close.acceptBreak). */
export function BreakDetailPage() {
  const { t } = useTranslation('finance');
  const { id = '' } = useParams();
  const [search] = useSearchParams();
  const hinted = search.get('period') ?? '';
  const period = periodPattern.test(hinted) ? hinted : '';
  const { money, dateTime } = useFormat();
  // TODO(hardening): the FIN contract has no get-by-id for a break; the screen finds it in the month list.
  const query = useReconBreaks({ period, definition: '', state: '' });
  const [dialog, setDialog] = useState<DialogName | null>(null);
  const found = query.data?.items.find((b) => b.breakId === id);
  const back = (
    <LinkButton variant="secondary" to="/finance/reconciliation">
      {t('recon.backToList')}
    </LinkButton>
  );

  return (
    <div className={styles.page}>
      <QueryView query={query}>
        {() => {
          if (!found) {
            return (
              <>
                <PageHeader
                  title={t('recon.detail.title')}
                  overline={t('overline')}
                  actions={back}
                />
                <Banner variant="warning" live="none" title={t('recon.detail.notFoundTitle')}>
                  {t('recon.detail.notFoundBody')}
                </Banner>
              </>
            );
          }
          const m = (amount: string) => money({ amount, currency: found.currency });
          const items: KeyValueItem[] = [
            {
              id: 'definition',
              label: t('recon.definition'),
              value: found.definition,
              kind: 'mono',
            },
            { id: 'period', label: t('recon.period'), value: found.period, kind: 'mono' },
            { id: 'kind', label: t('recon.kindLabel'), value: t(`recon.kind.${found.kind}`) },
            { id: 'currency', label: t('recon.currency'), value: found.currency, kind: 'mono' },
            {
              id: 'source',
              label: t('recon.sourceAmount'),
              value: m(found.sourceAmount),
              kind: 'money',
            },
            {
              id: 'ledger',
              label: t('recon.ledgerAmount'),
              value: m(found.ledgerAmount),
              kind: 'money',
            },
            {
              id: 'difference',
              label: t('recon.difference'),
              value: m(found.difference),
              kind: 'money',
            },
            {
              id: 'counts',
              label: t('recon.counts'),
              value:
                found.sourceCount === undefined && found.ledgerCount === undefined
                  ? undefined
                  : t('recon.countsValue', {
                      source: found.sourceCount ?? '—',
                      ledger: found.ledgerCount ?? '—',
                    }),
            },
            {
              id: 'found',
              label: t('recon.foundAt'),
              value: found.createdAt ? dateTime(found.createdAt) : undefined,
            },
          ];
          const decision: KeyValueItem[] = [
            { id: 'decidedBy', label: t('recon.detail.decidedBy'), value: found.decidedBy },
            {
              id: 'decidedAt',
              label: t('recon.detail.decidedAt'),
              value: found.decidedAt ? dateTime(found.decidedAt) : undefined,
            },
            { id: 'reason', label: t('recon.reason'), value: found.reason },
          ];
          const open = found.state === 'OPEN';
          return (
            <>
              <PageHeader
                title={t('recon.detail.title')}
                overline={t('overline')}
                recordId={found.definition}
                subtitle={<BreakStatePill state={found.state} />}
                actions={
                  <>
                    {open ? (
                      <Button
                        variant="primary"
                        onPress={() => {
                          setDialog('match');
                        }}
                      >
                        {t('recon.match.open')}
                      </Button>
                    ) : null}
                    {open ? (
                      <Button
                        variant="secondary"
                        onPress={() => {
                          setDialog('accept');
                        }}
                      >
                        {t('recon.accept.open')}
                      </Button>
                    ) : null}
                    {back}
                  </>
                }
              />
              {open ? (
                <Banner variant="warning" live="none" title={t('recon.detail.openTitle')}>
                  {t('recon.detail.openBody')}
                </Banner>
              ) : null}
              <div className={styles.grid}>
                <Section title={t('recon.detail.figures')} family="brand">
                  <KeyValueList aria-label={t('recon.detail.figures')} items={items} />
                </Section>
                <Section title={t('recon.detail.decision')} family="plum">
                  {open ? (
                    <p className={styles.muted}>{t('recon.detail.undecided')}</p>
                  ) : (
                    <KeyValueList aria-label={t('recon.detail.decision')} items={decision} />
                  )}
                </Section>
              </div>
              {dialog === 'match' ? (
                <MatchBreakDialog
                  breakId={found.breakId}
                  onClose={() => {
                    setDialog(null);
                  }}
                  onDone={() => {
                    setDialog(null);
                  }}
                />
              ) : null}
              {dialog === 'accept' ? (
                <AcceptBreaksDialog
                  period={found.period}
                  openBreaks={1}
                  onClose={() => {
                    setDialog(null);
                  }}
                  onDone={() => {
                    setDialog(null);
                  }}
                />
              ) : null}
            </>
          );
        }}
      </QueryView>
    </div>
  );
}
