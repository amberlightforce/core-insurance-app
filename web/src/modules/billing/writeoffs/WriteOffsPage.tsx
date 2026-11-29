import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  Button,
  EmptyState,
  StatusPill,
  actionsColumn,
  dateColumn,
  moneyColumn,
  queueColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useWriteOffs, type WriteOffState, type WriteOffView } from './api';
import { canOfferWriteOffDecision, canProposeWriteOff, isOwnWriteOff } from './roles';
import { DecideDialog, PostDialog, ProposeDialog } from './WriteOffDialogs';

const tone: Record<WriteOffState, 'pending-approval' | 'info' | 'error' | 'success'> = {
  PROPOSED: 'pending-approval',
  APPROVED: 'info',
  REJECTED: 'error',
  POSTED: 'success',
};

function StatePill({ state }: { state: WriteOffState }) {
  const { t } = useTranslation('billing');
  return (
    <StatusPill
      semantic={tone[state]}
      text={t(`writeOffs.state.${state}`)}
      announceChanges={false}
    />
  );
}

type Dialog =
  | { kind: 'propose' }
  | { kind: 'decide'; writeOff: WriteOffView; decision: 'APPROVE' | 'REJECT' }
  | { kind: 'post'; writeOff: WriteOffView };

function WriteOffTable({
  rows,
  label,
  emptyKind,
  emptyTitle,
  emptyBody,
  onAct,
}: {
  rows: readonly WriteOffView[];
  label: string;
  emptyKind: 'done' | 'first-use';
  emptyTitle: string;
  emptyBody: string;
  onAct: (dialog: Dialog) => void;
}) {
  const { t } = useTranslation('billing');
  const canPost = canProposeWriteOff();
  const columns = useMemo<DataColumn<WriteOffView>[]>(
    () => [
      queueColumn<WriteOffView>(
        'writeOff',
        t('writeOffs.columns.writeOff'),
        (w) => ({
          primary: t(`writeOffs.kind.${w.kind}`),
          id: `${w.invoiceNumber ?? w.invoiceId.slice(0, 8)} · ${w.reasonCode}`,
          fact: w.proposedBy,
        }),
        { size: 300 },
      ),
      moneyColumn<WriteOffView>('amount', t('writeOffs.columns.amount'), (w) => w.amount.amount, {
        currency: 'EUR',
      }),
      statusColumn<WriteOffView>(
        'state',
        t('writeOffs.columns.state'),
        (w) => w.state,
        (w) => <StatePill state={w.state} />,
        { size: 190 },
      ),
      dateColumn<WriteOffView>('proposed', t('writeOffs.columns.proposedAt'), (w) => w.proposedAt),
      textColumn<WriteOffView>('decidedBy', t('writeOffs.columns.decidedBy'), (w) => w.decidedBy),
      actionsColumn<WriteOffView>(t('writeOffs.columns.actions'), (w) => (
        <div className={styles.actions}>
          {w.state === 'PROPOSED' && canOfferWriteOffDecision(w.proposedBy) ? (
            <>
              <Button
                variant="primary"
                size="sm"
                onPress={() => {
                  onAct({ kind: 'decide', writeOff: w, decision: 'APPROVE' });
                }}
              >
                {t('writeOffs.decide.approve')}
              </Button>
              <Button
                variant="secondary"
                size="sm"
                onPress={() => {
                  onAct({ kind: 'decide', writeOff: w, decision: 'REJECT' });
                }}
              >
                {t('writeOffs.decide.reject')}
              </Button>
            </>
          ) : null}
          {w.state === 'PROPOSED' && isOwnWriteOff(w.proposedBy) ? (
            <span className={styles.muted}>{t('writeOffs.ownProposal')}</span>
          ) : null}
          {w.state === 'APPROVED' && canPost ? (
            <Button
              variant="primary"
              size="sm"
              onPress={() => {
                onAct({ kind: 'post', writeOff: w });
              }}
            >
              {t('writeOffs.post.submit')}
            </Button>
          ) : null}
        </div>
      )),
    ],
    [t, canPost, onAct],
  );
  return (
    <SimpleTable<WriteOffView>
      aria-label={label}
      columns={columns}
      data={[...rows]}
      getRowId={(w) => w.writeOffId}
      rowVariant="queue"
      emptyState={
        <EmptyState
          kind={emptyKind}
          headingLevel={3}
          headline={emptyTitle}
          description={emptyBody}
        />
      }
    />
  );
}

/** Write-off inbox: proposals waiting for a second person, then all write-offs. Approved ones are posted from here. */
export function WriteOffsPage() {
  const { t } = useTranslation('billing');
  const pending = useWriteOffs('PROPOSED');
  const all = useWriteOffs();
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const close = () => {
    setDialog(null);
  };

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('writeOffs.title')}
        description={t('writeOffs.subtitle')}
        actions={
          <>
            {canProposeWriteOff() ? (
              <Button
                variant="primary"
                onPress={() => {
                  setDialog({ kind: 'propose' });
                }}
              >
                {t('writeOffs.propose.open')}
              </Button>
            ) : null}
            <LinkButton variant="secondary" to="/billing/reconciliation">
              {t('reconciliation.open')}
            </LinkButton>
          </>
        }
      />
      <Section
        title={t('writeOffs.pendingTitle')}
        family="plum"
        count={pending.data?.items.length ?? 0}
      >
        <QueryView query={pending}>
          {(data) => (
            <WriteOffTable
              rows={data.items}
              label={t('writeOffs.pendingTitle')}
              emptyKind="done"
              emptyTitle={t('writeOffs.emptyPendingTitle')}
              emptyBody={t('writeOffs.emptyPendingBody')}
              onAct={setDialog}
            />
          )}
        </QueryView>
      </Section>
      <Section title={t('writeOffs.allTitle')} count={all.data?.items.length ?? 0}>
        <QueryView query={all}>
          {(data) => (
            <WriteOffTable
              rows={data.items}
              label={t('writeOffs.allTitle')}
              emptyKind="first-use"
              emptyTitle={t('writeOffs.emptyAllTitle')}
              emptyBody={t('writeOffs.emptyAllBody')}
              onAct={setDialog}
            />
          )}
        </QueryView>
      </Section>
      {dialog?.kind === 'propose' ? <ProposeDialog onClose={close} onDone={close} /> : null}
      {dialog?.kind === 'decide' ? (
        <DecideDialog
          writeOff={dialog.writeOff}
          decision={dialog.decision}
          onClose={close}
          onDone={close}
        />
      ) : null}
      {dialog?.kind === 'post' ? (
        <PostDialog writeOff={dialog.writeOff} onClose={close} onDone={close} />
      ) : null}
    </div>
  );
}
