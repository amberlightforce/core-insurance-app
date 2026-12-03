import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  Banner,
  Button,
  EmptyState,
  KeyValueList,
  Select,
  dateColumn,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
  type KeyValueItem,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import {
  screeningStatuses,
  useScreeningCases,
  type ScreeningCase,
  type ScreeningEvidence,
  type ScreeningStatus,
} from './api';
import { ProposeDialog, ReviewDialog } from './ScreeningDialogs';
import { CaseStatusPill } from './ScreeningParts';
import { isOwnProposal } from './roles';

type DialogName = 'propose' | 'approve' | 'reject';

const topScore = (c: ScreeningCase) => c.evidence.reduce((max, e) => Math.max(max, e.score), 0);

function EvidenceTable({ evidence }: { evidence: ScreeningEvidence[] }) {
  const { t } = useTranslation('party');
  const columns = useMemo<DataColumn<ScreeningEvidence>[]>(
    () => [
      textColumn<ScreeningEvidence>('list', t('screening.evidence.list'), (e) => e.listName, {
        size: 180,
      }),
      textColumn<ScreeningEvidence>('name', t('screening.evidence.name'), (e) => e.matchedName),
      textColumn<ScreeningEvidence>(
        'score',
        t('screening.evidence.score'),
        (e) => `${String(e.score)} / 100`,
        {
          size: 110,
        },
      ),
      textColumn<ScreeningEvidence>('reason', t('screening.evidence.reason'), (e) => e.reason),
    ],
    [t],
  );
  return (
    <SimpleTable<ScreeningEvidence>
      aria-label={t('screening.evidence.title')}
      columns={columns}
      data={evidence}
      getRowId={(e) => `${e.listName}|${e.matchedName}`}
      getRowLabel={(e) => e.matchedName}
    />
  );
}

/** One case: what was screened, the hits found (evidence) and where the maker-checker decision stands. */
function CaseDetail({
  item,
  onDecided,
}: {
  item: ScreeningCase;
  onDecided: (updated: ScreeningCase) => void;
}) {
  const { t } = useTranslation('party');
  const { dateTime } = useFormat();
  const [dialog, setDialog] = useState<DialogName | null>(null);
  const own = isOwnProposal(item.proposedBy);
  const close = () => {
    setDialog(null);
  };
  const done = (updated: ScreeningCase) => {
    setDialog(null);
    onDecided(updated);
  };

  const facts: KeyValueItem[] = [
    { id: 'subject', label: t('screening.subject'), value: item.subjectName ?? undefined },
    {
      id: 'country',
      label: t('screening.country'),
      value: item.country ?? undefined,
      kind: 'mono',
    },
    {
      id: 'caller',
      label: t('screening.caller'),
      value: `${item.callerRef.module} · ${item.callerRef.type}`,
    },
    {
      id: 'lists',
      label: t('screening.lists'),
      value: item.listVersions.length ? item.listVersions.join(', ') : undefined,
      kind: 'mono',
    },
    { id: 'opened', label: t('screening.opened'), value: dateTime(item.createdAt) },
  ];
  const final = item.status === 'CLEARED' || item.status === 'TRUE_MATCH';
  const decision: KeyValueItem[] = [
    {
      id: 'proposed',
      label: t('screening.proposedDecision'),
      value: item.proposedDecision ? t(`screening.decision.${item.proposedDecision}`) : undefined,
    },
    { id: 'proposedBy', label: t('screening.proposedBy'), value: item.proposedBy ?? undefined },
    {
      id: 'proposedAt',
      label: t('screening.proposedAt'),
      value: item.proposedAt ? dateTime(item.proposedAt) : undefined,
    },
    {
      id: 'proposalComment',
      label: t('screening.rationale'),
      value: item.proposalComment ?? undefined,
    },
    ...(final
      ? [
          { id: 'decidedBy', label: t('screening.decidedBy'), value: item.decidedBy ?? undefined },
          {
            id: 'decidedAt',
            label: t('screening.decidedAt'),
            value: item.decidedAt ? dateTime(item.decidedAt) : undefined,
          },
          {
            id: 'decisionComment',
            label: t('screening.comment'),
            value: item.decisionComment ?? undefined,
          },
        ]
      : []),
  ];

  return (
    <>
      <div className={styles.grid}>
        <Section title={t('screening.caseTitle', { number: item.caseNumber })} family="brand">
          <div className={styles.stack}>
            <div>
              <CaseStatusPill status={item.status} />
            </div>
            <KeyValueList
              aria-label={t('screening.caseTitle', { number: item.caseNumber })}
              items={facts}
            />
          </div>
        </Section>
        <Section title={t('screening.decisionTitle')} family="plum">
          <div className={styles.stack}>
            {item.status === 'OPEN' ? (
              <p className={styles.muted}>{t('screening.undecided')}</p>
            ) : (
              <KeyValueList aria-label={t('screening.decisionTitle')} items={decision} />
            )}
            {item.status === 'PENDING_APPROVAL' && own ? (
              <Banner variant="info" live="none" title={t('screening.ownTitle')}>
                {t('screening.ownBody')}
              </Banner>
            ) : null}
            {item.status === 'TRUE_MATCH' ? (
              <Banner variant="danger" live="none" title={t('screening.blockedTitle')}>
                {t('screening.blockedBody')}
              </Banner>
            ) : null}
            <div className={styles.actions}>
              {item.status === 'OPEN' ? (
                <Button
                  variant="primary"
                  onPress={() => {
                    setDialog('propose');
                  }}
                >
                  {t('screening.propose.open')}
                </Button>
              ) : null}
              {item.status === 'PENDING_APPROVAL' && !own ? (
                <>
                  <Button
                    variant="primary"
                    onPress={() => {
                      setDialog('approve');
                    }}
                  >
                    {t('screening.approve.open')}
                  </Button>
                  <Button
                    variant="secondary"
                    onPress={() => {
                      setDialog('reject');
                    }}
                  >
                    {t('screening.reject.open')}
                  </Button>
                </>
              ) : null}
            </div>
          </div>
        </Section>
      </div>
      <Section title={t('screening.evidence.title')} family="info" count={item.evidence.length}>
        {item.evidence.length === 0 ? (
          <p className={styles.muted}>{t('screening.evidence.none')}</p>
        ) : (
          <EvidenceTable evidence={item.evidence} />
        )}
      </Section>
      {dialog === 'propose' ? (
        <ProposeDialog caseId={item.caseId} onClose={close} onDone={done} />
      ) : null}
      {dialog === 'approve' || dialog === 'reject' ? (
        <ReviewDialog
          caseId={item.caseId}
          action={dialog === 'approve' ? 'APPROVE' : 'REJECT'}
          proposed={item.proposedDecision ?? 'CLEAR'}
          onClose={close}
          onDone={done}
        />
      ) : null}
    </>
  );
}

/** Screening case queue (pty.Screening.caseGet, caseDecide): sanctions hits waiting for a decision, with a second approver. */
export function ScreeningQueuePage() {
  const { t } = useTranslation('party');
  const [status, setStatus] = useState<ScreeningStatus | ''>('OPEN');
  // The picked case is kept as a snapshot: a decision moves it out of the filtered list but the detail stays.
  const [picked, setPicked] = useState<ScreeningCase | null>(null);
  const query = useScreeningCases(status);
  const current = query.data?.items.find((c) => c.caseId === picked?.caseId) ?? picked;

  const columns = useMemo<DataColumn<ScreeningCase>[]>(
    () => [
      identifierColumn<ScreeningCase>(
        'number',
        t('screening.columns.number'),
        (c) => c.caseNumber,
        {
          size: 170,
        },
      ),
      textColumn<ScreeningCase>('subject', t('screening.columns.subject'), (c) => c.subjectName),
      statusColumn<ScreeningCase>(
        'status',
        t('screening.columns.status'),
        (c) => c.status,
        (c) => <CaseStatusPill status={c.status} />,
        { size: 250 },
      ),
      textColumn<ScreeningCase>(
        'score',
        t('screening.columns.score'),
        (c) => (c.evidence.length ? `${String(topScore(c))} / 100` : undefined),
        { size: 110 },
      ),
      textColumn<ScreeningCase>(
        'hits',
        t('screening.columns.hits'),
        (c) => String(c.evidence.length),
        {
          size: 80,
        },
      ),
      dateColumn<ScreeningCase>('opened', t('screening.columns.opened'), (c) => c.createdAt),
    ],
    [t],
  );

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        title={t('screening.title')}
        overline={t('overline')}
        description={t('screening.lead')}
        actions={
          <LinkButton variant="secondary" to="/parties">
            {t('screening.back')}
          </LinkButton>
        }
      />
      <Section title={t('screening.queue')} family="brand" count={query.data?.items.length}>
        <div className={styles.stack}>
          <div className={styles.row}>
            <Select
              label={t('screening.columns.status')}
              value={status === '' ? 'ALL' : status}
              onChange={(v) => {
                setStatus(v && v !== 'ALL' ? (v as ScreeningStatus) : '');
                setPicked(null);
              }}
              options={[
                { id: 'ALL', label: t('screening.allStatuses') },
                ...screeningStatuses.map((s) => ({ id: s, label: t(`screening.status.${s}`) })),
              ]}
            />
          </div>
          <QueryView query={query}>
            {(page) =>
              page.items.length === 0 ? (
                <EmptyState
                  kind="first-use"
                  illustration={<></>}
                  headingLevel={3}
                  headline={t('screening.emptyTitle')}
                  description={t('screening.emptyBody')}
                />
              ) : (
                <div className={styles.stack}>
                  <p className={styles.muted}>{t('screening.queueHelp')}</p>
                  <SimpleTable<ScreeningCase>
                    aria-label={t('screening.queue')}
                    columns={columns}
                    data={page.items}
                    getRowId={(c) => c.caseId}
                    getRowLabel={(c) => c.caseNumber}
                    openOnClick
                    onOpen={(c) => {
                      setPicked(c);
                    }}
                  />
                </div>
              )
            }
          </QueryView>
        </div>
      </Section>
      {current ? <CaseDetail key={current.caseId} item={current} onDecided={setPicked} /> : null}
    </div>
  );
}
