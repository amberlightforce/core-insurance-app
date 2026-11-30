import { useEffect, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  Banner,
  Button,
  EmptyState,
  KeyValueList,
  Select,
  StatusPill,
  dateColumn,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import { useFormat } from '../../staff/useFormat';
import {
  requestStatuses,
  useCanUseRequests,
  useIsRequestManager,
  useRequest,
  useRequestList,
  type RequestMessage,
  type RequestStatus,
  type SlaStatus,
  type WorkRequest,
} from './api';
import {
  ComplaintDialog,
  NewRequestDialog,
  TextActionDialog,
  type TextAction,
} from './RequestDialogs';
import staff from '../../staff/staff.module.css';
import styles from './requests.module.css';

const ALL = 'ALL';
type Dialog = TextAction | 'complaint' | null;

const statusSemantic: Record<RequestStatus, 'info' | 'warning' | 'success' | 'disabled'> = {
  OPEN: 'info',
  INFO_REQUESTED: 'warning',
  ANSWERED: 'success',
  WITHDRAWN: 'disabled',
  CLOSED: 'disabled',
  CONVERTED: 'disabled',
};

const slaSemantic: Record<SlaStatus, 'info' | 'success' | 'breached'> = {
  RUNNING: 'info',
  MET: 'success',
  BREACHED: 'breached',
};

function StatusBadge({ status }: { status: RequestStatus }) {
  const { t } = useTranslation('work');
  return <StatusPill semantic={statusSemantic[status]} text={t(`requests.statuses.${status}`)} />;
}

function SlaBadge({ sla }: { sla: SlaStatus }) {
  const { t } = useTranslation('work');
  return <StatusPill semantic={slaSemantic[sla]} text={t(`requests.sla.${sla}`)} />;
}

function Thread({ messages }: { messages: RequestMessage[] }) {
  const { t } = useTranslation('work');
  const format = useFormat();
  const accent = (kind: RequestMessage['kind']) =>
    kind === 'REPLY' ? styles.messageStaff : kind === 'INFO_REQUEST' ? styles.messageInfo : '';
  return (
    <ol className={styles.thread} aria-label={t('requests.thread')}>
      {messages.map((m, i) => (
        <li
          key={`${m.at}-${String(i)}`}
          className={[styles.message, accent(m.kind)].filter(Boolean).join(' ')}
        >
          <div className={styles.messageMeta}>
            <strong>{t(`requests.kinds.${m.kind}`)}</strong>
            <span>{m.author}</span>
            <span>{format.dateTime(m.at)}</span>
          </div>
          <p className={styles.messageBody}>{m.body}</p>
        </li>
      ))}
    </ol>
  );
}

/** The selected request: facts, the message thread and the commands its status allows. */
function Viewer({ id }: { id: string }) {
  const { t } = useTranslation('work');
  const format = useFormat();
  const query = useRequest(id);
  const manager = useIsRequestManager();
  const [dialog, setDialog] = useState<Dialog>(null);
  const close = () => {
    setDialog(null);
  };

  return (
    <QueryView query={query}>
      {(request) => {
        const live = request.status === 'OPEN' || request.status === 'INFO_REQUESTED';
        const closable = live || request.status === 'ANSWERED';
        return (
          <div className={styles.viewer}>
            <div className={styles.row}>
              <span className="ds-mono">{request.number}</span>
              <StatusBadge status={request.status} />
              <SlaBadge sla={request.slaStatus} />
              {request.finalStatus ? (
                <StatusPill semantic="locked" text={t(`requests.final.${request.finalStatus}`)} />
              ) : null}
            </div>
            <p className={styles.subject}>{request.subject}</p>
            {request.complaintNumber ? (
              <Banner variant="info" title={t('requests.convertedTitle')}>
                {t('requests.convertedBody', { number: request.complaintNumber })}
              </Banner>
            ) : null}
            {!closable && request.closeReason && !request.complaintNumber ? (
              <Banner variant="info" title={t('requests.closedTitle')}>
                {request.closeReason}
              </Banner>
            ) : null}
            <KeyValueList
              aria-label={t('requests.viewer.title')}
              items={[
                {
                  id: 'type',
                  label: t('requests.viewer.type'),
                  value: request.requestType,
                  kind: 'mono',
                },
                {
                  id: 'object',
                  label: t('requests.viewer.object'),
                  value: request.objectRef,
                  kind: 'mono',
                },
                {
                  id: 'requester',
                  label: t('requests.viewer.requester'),
                  value: `${request.requesterRealm} · ${request.requesterRef}`,
                },
                {
                  id: 'channel',
                  label: t('requests.viewer.channel'),
                  value: request.channel,
                  kind: 'mono',
                },
                {
                  id: 'activity',
                  label: t('requests.viewer.activity'),
                  value: `${request.activityNumber} · ${request.queue}`,
                  kind: 'mono',
                },
                {
                  id: 'target',
                  label: t('requests.viewer.target'),
                  value: format.dateTime(request.targetAt),
                },
                {
                  id: 'answered',
                  label: t('requests.viewer.answered'),
                  value: request.answeredAt ? format.dateTime(request.answeredAt) : null,
                },
                {
                  id: 'closed',
                  label: t('requests.viewer.closed'),
                  value: request.closedAt ? format.dateTime(request.closedAt) : null,
                },
              ]}
            />
            <Thread messages={request.messages ?? []} />
            <div className={styles.row}>
              <Button
                variant="primary"
                isDisabled={!live}
                onPress={() => {
                  setDialog('reply');
                }}
              >
                {t('requests.actions.reply')}
              </Button>
              <Button
                variant="secondary"
                isDisabled={request.status !== 'OPEN'}
                onPress={() => {
                  setDialog('requestInfo');
                }}
              >
                {t('requests.actions.requestInfo')}
              </Button>
              <Button
                variant="secondary"
                isDisabled={!closable}
                onPress={() => {
                  setDialog('close');
                }}
              >
                {t('requests.actions.close')}
              </Button>
              <Button
                variant="danger"
                isDisabled={!live}
                onPress={() => {
                  setDialog('withdraw');
                }}
              >
                {t('requests.actions.withdraw')}
              </Button>
              {manager ? (
                <Button
                  variant="secondary"
                  isDisabled={!closable}
                  onPress={() => {
                    setDialog('complaint');
                  }}
                >
                  {t('requests.actions.toComplaint')}
                </Button>
              ) : null}
            </div>
            {dialog === 'complaint' ? (
              <ComplaintDialog request={request} onClose={close} />
            ) : dialog ? (
              <TextActionDialog action={dialog} request={request} onClose={close} />
            ) : null}
          </div>
        );
      }}
    </QueryView>
  );
}

/**
 * Back-office requests (BO-WRK-10): the queue of wrk.Request.list with a status filter and a viewer with the
 * message thread and the reply, request-information, withdraw, close and convert-to-complaint commands.
 * TODO(hardening): the object reference is typed as MOD/Type/id (no object search); the SLA pause while
 * information is requested is not shown because the API does not model it yet.
 */
export function RequestsPage() {
  const { t } = useTranslation('work');
  const allowed = useCanUseRequests();
  const [status, setStatus] = useState<string>(ALL);
  const [selected, setSelected] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const query = useRequestList(status === ALL ? null : (status as RequestStatus));
  const viewerRef = useRef<HTMLDivElement>(null);

  // On a narrow screen the viewer sits far below the queue: bring it into view when a request is picked.
  useEffect(() => {
    if (selected) viewerRef.current?.scrollIntoView({ block: 'start', behavior: 'smooth' });
  }, [selected]);

  const columns = useMemo<DataColumn<WorkRequest>[]>(
    () => [
      identifierColumn<WorkRequest>('number', t('requests.columns.number'), (r) => r.number, {
        size: 230,
      }),
      textColumn<WorkRequest>('subject', t('requests.columns.subject'), (r) => r.subject, {
        size: 260,
      }),
      statusColumn<WorkRequest>(
        'status',
        t('requests.columns.status'),
        (r) => r.status,
        (r) => <StatusBadge status={r.status} />,
      ),
      statusColumn<WorkRequest>(
        'sla',
        t('requests.columns.sla'),
        (r) => r.slaStatus,
        (r) => <SlaBadge sla={r.slaStatus} />,
      ),
      identifierColumn<WorkRequest>('object', t('requests.columns.object'), (r) => r.objectRef),
      dateColumn<WorkRequest>('target', t('requests.columns.target'), (r) => r.targetAt),
    ],
    [t],
  );

  if (!allowed) {
    return (
      <div className={staff.page}>
        <PageHeader
          variant="landing"
          title={t('requests.title')}
          overline={t('requests.overline')}
        />
        <Banner variant="warning" title={t('requests.forbidden')} />
      </div>
    );
  }

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        title={t('requests.title')}
        overline={t('requests.overline')}
        description={t('requests.lead')}
        actions={
          <Button
            variant="primary"
            onPress={() => {
              setCreating(true);
            }}
          >
            {t('requests.new.open')}
          </Button>
        }
      />
      <Section family="teal" title={t('requests.queue.title')}>
        <Select
          label={t('requests.queue.filter')}
          options={[
            { id: ALL, label: t('requests.queue.all') },
            ...requestStatuses.map((s) => ({ id: s, label: t(`requests.statuses.${s}`) })),
          ]}
          value={status}
          onChange={(v) => {
            if (v) {
              setStatus(v);
              setSelected(null);
            }
          }}
        />
        <QueryView query={query}>
          {({ requests }) => (
            <>
              <SimpleTable<WorkRequest>
                aria-label={t('requests.queue.title')}
                columns={columns}
                data={requests}
                getRowId={(r) => r.id}
                getRowLabel={(r) => r.number}
                onOpen={(r) => {
                  setSelected(r.id);
                }}
                openOnClick
                emptyState={
                  <EmptyState
                    kind="first-use"
                    illustration={<></>}
                    headingLevel={3}
                    headline={t('requests.queue.emptyTitle')}
                    description={t('requests.queue.emptyBody')}
                  />
                }
              />
              {query.hasNextPage ? (
                <div className={styles.loadMore}>
                  <Button
                    variant="secondary"
                    isLoading={query.isFetchingNextPage}
                    onPress={() => void query.fetchNextPage()}
                  >
                    {t('requests.queue.loadMore')}
                  </Button>
                </div>
              ) : null}
            </>
          )}
        </QueryView>
      </Section>
      <div ref={viewerRef} className={styles.viewerAnchor}>
        <Section family="plum" title={t('requests.viewer.title')}>
          {selected ? (
            <Viewer key={selected} id={selected} />
          ) : (
            <p className={styles.muted}>{t('requests.viewer.pick')}</p>
          )}
        </Section>
      </div>
      {creating ? (
        <NewRequestDialog
          onClose={() => {
            setCreating(false);
          }}
        />
      ) : null}
    </div>
  );
}
