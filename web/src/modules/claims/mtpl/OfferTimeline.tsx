import { useState } from 'react';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';

import type { ClaimView, ExposureView } from '../../../api/types';
import { Banner, Button, StatusPill } from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { useFormat } from '../../staff/useFormat';
import { AcceptOfferDialog, IssueOfferDialog, RepairAgreementDialog } from './OfferDialogs';
import { ClockPill } from './ClockPill';
import { isConfirmedLegalStatus } from './clock';
import type { ExposureClockView, StatutoryOfferView } from './api';
import styles from './mtpl.module.css';
import { clockState } from './clock';

type Dialog =
  | { kind: 'issue' }
  | { kind: 'accept'; offer: StatutoryOfferView }
  | { kind: 'repair'; offer: StatutoryOfferView }
  | null;

interface Step {
  key: string;
  label: string;
  state: 'done' | 'current' | 'late' | 'todo';
  meta?: string;
  clock?: ExposureClockView;
  extra?: React.ReactNode;
}

/** Legal status of a clock value: anything not confirmed is shown as Unverified (it fails closed in Production). */
export function LegalStatusPill({ status }: { status: string }) {
  const { t } = useTranslation('claims');
  const confirmed = isConfirmedLegalStatus(status);
  return (
    <StatusPill
      semantic={confirmed ? 'success' : 'warning'}
      text={confirmed ? t('mtpl.legal.confirmed') : t('mtpl.legal.unverified')}
      announceChanges={false}
    />
  );
}

function stepsOf(
  exposure: ExposureView,
  offers: StatutoryOfferView[],
  now: number,
  t: TFunction<'claims'>,
  fmt: ReturnType<typeof useFormat>,
  claimId: string,
): Step[] {
  const clocks = exposure.statutoryClocks ?? [];
  const byId = new Map(clocks.map((c) => [c.instanceId, c]));
  const used = new Set<string>();
  const steps: Step[] = [];
  const offerClock = clocks.find((c) => c.clockCode === 'CLM_MTPL_OFFER');
  if (offerClock) {
    used.add(offerClock.instanceId);
    const s = clockState(offerClock, now);
    steps.push({
      key: 'offer-clock',
      label: t('mtpl.step.offerPeriod'),
      state: s === 'met' ? 'done' : s === 'breached' ? 'late' : 'current',
      clock: offerClock,
    });
  }
  for (const offer of offers) {
    steps.push({
      key: `${offer.offerId}-issued`,
      label: t(`mtpl.offerKind.${offer.kind}`),
      state: 'done',
      meta: [
        offer.amount ? fmt.money(offer.amount) : null,
        t('mtpl.step.issuedAt', { when: fmt.dateTime(offer.issuedAt) }),
      ]
        .filter(Boolean)
        .join(' · '),
    });
    steps.push({
      key: `${offer.offerId}-delivered`,
      label: t('mtpl.step.delivered'),
      state: 'done',
      meta: t('mtpl.step.deliveredAt', {
        when: fmt.dateTime(offer.deliveredAt),
        evidence: offer.deliveryEvidenceId.slice(0, 8),
      }),
    });
    const pay = offer.paymentClockId ? byId.get(offer.paymentClockId) : undefined;
    if (pay) {
      used.add(pay.instanceId);
      const s = clockState(pay, now);
      steps.push({
        key: `${offer.offerId}-pay`,
        label: t('mtpl.step.paymentPeriod'),
        state:
          s === 'met' ? 'done' : s === 'breached' ? 'late' : s === 'cancelled' ? 'done' : 'current',
        clock: pay,
        extra: <LegalStatusPill status={offer.clockLegalStatus} />,
      });
    }
    if (offer.status === 'ACCEPTED') {
      steps.push({
        key: `${offer.offerId}-accepted`,
        label: t('mtpl.step.accepted'),
        state: 'done',
        meta: t('mtpl.step.acceptedAt', { when: fmt.dateTime(offer.acceptedAt) }),
        extra: offer.paymentSetId ? (
          <LinkButton to={`/claims/${claimId}?tab=financials`}>
            {t('mtpl.step.paymentSet')}
          </LinkButton>
        ) : null,
      });
    } else if (offer.status === 'REPAIR_AGREED') {
      const rep = offer.repairClockId ? byId.get(offer.repairClockId) : undefined;
      if (rep) used.add(rep.instanceId);
      steps.push({
        key: `${offer.offerId}-repair`,
        label: t('mtpl.step.repairAgreed'),
        state: 'done',
        meta: t('mtpl.step.repairAt', { when: fmt.dateTime(offer.repairAgreedAt) }),
        ...(rep ? { clock: rep } : {}),
      });
    }
  }
  for (const c of clocks.filter((x) => !used.has(x.instanceId))) {
    const s = clockState(c, now);
    steps.push({
      key: c.instanceId,
      label: t(`mtpl.clockCode.${c.clockCode}`, { defaultValue: c.clockCode }),
      state: s === 'met' || s === 'cancelled' ? 'done' : s === 'breached' ? 'late' : 'current',
      clock: c,
    });
  }
  return steps;
}

/** One third-party MTPL exposure: its statutory clocks and offers as a timeline, with the offer actions. */
export function OfferTimeline({
  claim,
  exposure,
  offers,
  now,
  canAct,
}: {
  claim: ClaimView;
  exposure: ExposureView;
  offers: StatutoryOfferView[];
  now: number;
  canAct: boolean;
}) {
  const { t } = useTranslation('claims');
  const fmt = useFormat();
  const [dialog, setDialog] = useState<Dialog>(null);
  const claimId = claim.summary.claimId;
  const mine = offers.filter((o) => o.exposureId === exposure.exposureId);
  const steps = stepsOf(exposure, mine, now, t, fmt, claimId);
  const unverified = mine.some((o) => !isConfirmedLegalStatus(o.clockLegalStatus));
  const exposureOpen = exposure.status === 'OPEN' && claim.summary.status === 'OPEN';
  const offer = mine.find((o) => o.kind === 'REASONED_OFFER');
  const waiting = offer?.status === 'ISSUED' ? offer : null;

  return (
    <section
      className={styles.card}
      aria-label={t('mtpl.exposureLabel', { number: exposure.exposureNumber })}
      data-testid={`mtpl-${exposure.exposureNumber}`}
    >
      <div className={styles.cardHead}>
        <h3 className={styles.cardTitle}>
          <span className={styles.mono}>{exposure.exposureNumber}</span>
          <span>{t(`exposure.kinds.${exposure.kind}`, { defaultValue: exposure.kind })}</span>
        </h3>
        {canAct && exposureOpen ? (
          <div>
            {mine.length === 0 ? (
              <Button
                size="sm"
                onPress={() => {
                  setDialog({ kind: 'issue' });
                }}
              >
                {t('mtpl.actions.issue')}
              </Button>
            ) : null}
            {waiting ? (
              <>
                <Button
                  size="sm"
                  onPress={() => {
                    setDialog({ kind: 'accept', offer: waiting });
                  }}
                >
                  {t('mtpl.actions.accept')}
                </Button>{' '}
                <Button
                  size="sm"
                  variant="secondary"
                  onPress={() => {
                    setDialog({ kind: 'repair', offer: waiting });
                  }}
                >
                  {t('mtpl.actions.repair')}
                </Button>
              </>
            ) : null}
          </div>
        ) : null}
      </div>
      {unverified ? (
        <Banner variant="warning" title={t('mtpl.legal.bannerTitle')} live="none">
          {t('mtpl.legal.bannerBody')}
        </Banner>
      ) : null}
      {steps.length === 0 ? (
        <p className="ds-caption">{t('mtpl.noClocks')}</p>
      ) : (
        <ol className={styles.steps} aria-label={t('mtpl.timelineLabel')}>
          {steps.map((s) => (
            <li key={s.key} className={styles.step} data-state={s.state}>
              <span className={styles.node} aria-hidden="true" />
              <div className={styles.stepBody}>
                <div className={styles.stepLine}>
                  <span className={styles.stepLabel}>{s.label}</span>
                  {s.extra}
                </div>
                {s.meta ? <span className={styles.stepMeta}>{s.meta}</span> : null}
                {s.clock ? <ClockPill clock={s.clock} now={now} hideLabel /> : null}
              </div>
            </li>
          ))}
        </ol>
      )}
      {dialog?.kind === 'issue' ? (
        <IssueOfferDialog
          claim={claim}
          exposure={exposure}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
      {dialog?.kind === 'accept' ? (
        <AcceptOfferDialog
          claimId={claimId}
          offer={dialog.offer}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
      {dialog?.kind === 'repair' ? (
        <RepairAgreementDialog
          claimId={claimId}
          offer={dialog.offer}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
    </section>
  );
}
