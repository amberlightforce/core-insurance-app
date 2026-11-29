import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { Banner, Button, KeyValueList } from '../../../design-system';
import { LinkButton } from '../../staff/LinkButton';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import staff from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { ApprovalDialog, type DialogKind } from './Dialogs';
import { useApproval, useIsMaker, type ApprovalGetResponse } from './api';
import { Age, ApprovalStatusPill } from './parts';
import { useTypeLabel } from './text';

const show = (value: unknown): string =>
  typeof value === 'string' ? value : JSON.stringify(value);

function Detail({ data }: { data: ApprovalGetResponse }) {
  const { t } = useTranslation('platform');
  const fmt = useFormat();
  const typeLabel = useTypeLabel();
  const { request, decision } = data;
  const isMaker = useIsMaker(request);
  const [dialog, setDialog] = useState<DialogKind | null>(null);
  const pending = request.status === 'PendingApproval';
  const diff = Object.entries(request.diff ?? {});

  return (
    <div className={staff.page}>
      <PageHeader
        overline={t('approvals.overline')}
        title={typeLabel(request.type)}
        recordId={request.type}
        subtitle={<ApprovalStatusPill status={request.status} />}
        facts={[
          { id: 'maker', label: t('approvals.columns.maker'), value: request.maker.id },
          {
            id: 'age',
            label: t('approvals.columns.age'),
            value: <Age from={request.requestedAt} />,
          },
          ...(request.authority.amount
            ? [
                {
                  id: 'amount',
                  label: t('approvals.columns.amount'),
                  value: fmt.money(request.authority.amount),
                },
              ]
            : []),
        ]}
        actions={
          <>
            <LinkButton variant="secondary" to="/admin/approvals">
              {t('approvals.back')}
            </LinkButton>
            {pending && isMaker ? (
              <Button
                variant="secondary"
                onPress={() => {
                  setDialog('Withdraw');
                }}
              >
                {t('approvals.withdraw')}
              </Button>
            ) : null}
            {pending && !isMaker ? (
              <>
                <Button
                  variant="danger"
                  onPress={() => {
                    setDialog('Reject');
                  }}
                >
                  {t('approvals.reject')}
                </Button>
                <Button
                  variant="primary"
                  onPress={() => {
                    setDialog('Approve');
                  }}
                >
                  {t('approvals.approve')}
                </Button>
              </>
            ) : null}
          </>
        }
      />
      {pending && isMaker ? (
        <Banner variant="warning" title={t('approvals.sod.title')}>
          {t('approvals.sod.body')}
        </Banner>
      ) : null}
      <Section title={t('approvals.detail.request')} family="brand">
        <KeyValueList
          aria-label={t('approvals.detail.request')}
          items={[
            {
              id: t('approvals.columns.type'),
              label: t('approvals.columns.type'),
              value: `${typeLabel(request.type)} (${request.type})`,
            },
            {
              id: t('approvals.columns.subject'),
              label: t('approvals.columns.subject'),
              value: `${request.objectRef.module} · ${request.objectRef.type} · ${request.objectRef.id}`,
            },
            {
              id: t('approvals.columns.maker'),
              label: t('approvals.columns.maker'),
              value: request.maker.id,
            },
            {
              id: t('approvals.detail.requestedAt'),
              label: t('approvals.detail.requestedAt'),
              value: fmt.dateTime(request.requestedAt),
            },
            {
              id: t('approvals.detail.referralRole'),
              label: t('approvals.detail.referralRole'),
              value: request.referralRole,
            },
            {
              id: t('approvals.columns.authority'),
              label: t('approvals.columns.authority'),
              value: request.authority.type,
            },
            {
              id: t('approvals.columns.amount'),
              label: t('approvals.columns.amount'),
              value: request.authority.amount ? fmt.money(request.authority.amount) : '—',
            },
            {
              id: t('approvals.detail.reason'),
              label: t('approvals.detail.reason'),
              value: request.reason ?? '—',
            },
            {
              id: t('approvals.detail.hash'),
              label: t('approvals.detail.hash'),
              value: request.payloadHash,
            },
          ]}
        />
      </Section>
      <Section title={t('approvals.detail.diff')} family="teal" count={diff.length}>
        {diff.length === 0 ? (
          <p className={staff.muted}>{t('approvals.detail.noDiff')}</p>
        ) : (
          <KeyValueList
            aria-label={t('approvals.detail.diff')}
            items={diff.map(([key, value]) => ({ id: key, label: key, value: show(value) }))}
          />
        )}
      </Section>
      {decision ? (
        <Section title={t('approvals.detail.decision')} family="plum">
          <KeyValueList
            aria-label={t('approvals.detail.decision')}
            items={[
              {
                id: t('approvals.detail.outcome'),
                label: t('approvals.detail.outcome'),
                value: t(`approvals.status.${decision.decision}`),
              },
              {
                id: t('approvals.detail.checker'),
                label: t('approvals.detail.checker'),
                value: decision.checker.id,
              },
              {
                id: t('approvals.detail.decidedAt'),
                label: t('approvals.detail.decidedAt'),
                value: fmt.dateTime(decision.decidedAt),
              },
              {
                id: t('approvals.detail.comment'),
                label: t('approvals.detail.comment'),
                value: decision.comment ?? '—',
              },
            ]}
          />
        </Section>
      ) : null}
      {dialog ? (
        <ApprovalDialog
          kind={dialog}
          request={request}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
    </div>
  );
}

/** /admin/approvals/:id: the request with its subject, maker, diff and decision, and the decide or withdraw actions. */
export function ApprovalDetailPage() {
  const { t } = useTranslation('platform');
  const { id = '' } = useParams();
  const query = useApproval(id);
  return (
    <QueryView query={query} notFoundMessage={t('approvals.notFound')}>
      {(data) => <Detail data={data} />}
    </QueryView>
  );
}
