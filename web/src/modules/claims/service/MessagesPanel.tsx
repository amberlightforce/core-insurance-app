import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import type { ClaimView } from '../../../api/types';
import {
  Button,
  EmptyState,
  Select,
  StatusPill,
  TextField,
  announce,
} from '../../../design-system';
import { Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { ActionDialog } from '../ActionDialog';
import {
  useConversation,
  useScheduleMessage,
  useSendMessage,
  type ConversationMessageView,
} from './api';

const channels = ['EMAIL', 'SMS', 'LETTER'] as const;
const semantic = {
  SCHEDULED: 'pending-approval',
  SENT: 'success',
  FAILED: 'error',
  CANCELLED: 'read-only',
} as const;

function ComposeDialog({ claim, onClose }: { claim: ClaimView; onClose: () => void }) {
  const { t, i18n } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const claimId = claim.summary.claimId;
  const send = useSendMessage(claimId);
  const schedule = useScheduleMessage(claimId);
  const [channel, setChannel] = useState<string | null>('EMAIL');
  const [text, setText] = useState('');
  const [when, setWhen] = useState('');
  const [tried, setTried] = useState(false);
  const mutation = when ? schedule : send;
  const whenInvalid = when !== '' && !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(when);

  const submit = async () => {
    setTried(true);
    if (!channel || !text.trim() || whenInvalid) return;
    const base = {
      claimId,
      recipientPartyId: claim.summary.insuredPartyId,
      channel: channel as (typeof channels)[number],
      language: i18n.language.startsWith('en') ? ('en' as const) : ('el' as const),
      text: text.trim(),
    };
    try {
      if (when) {
        const request = { ...base, sendAt: `${when}:00Z` };
        await schedule.mutateAsync({ request, key: keyFor(request) });
      } else {
        await send.mutateAsync({ request: base, key: keyFor(base) });
      }
      release();
      announce(t(when ? 'msg.scheduled' : 'msg.sent'));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };

  return (
    <ActionDialog
      title={t('msg.compose.title')}
      lead={t('msg.compose.lead')}
      submitLabel={t(when ? 'msg.compose.schedule' : 'msg.compose.send')}
      failedTitle={t('msg.compose.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <div className={styles.grid}>
        <Select
          label={t('msg.compose.channel')}
          isRequired
          options={channels.map((c) => ({ id: c, label: t(`msg.channels.${c}`) }))}
          value={channel}
          onChange={setChannel}
        />
        <TextField
          label={t('msg.compose.sendAt')}
          helperText={t('msg.compose.sendAtHelp')}
          mono
          placeholder="2026-12-01T09:00"
          value={when}
          onChange={setWhen}
          {...(tried && whenInvalid ? { errorMessage: t('msg.compose.errors.sendAt') } : {})}
        />
      </div>
      <TextField
        label={t('msg.compose.text')}
        multiline
        isRequired
        maxLength={4000}
        value={text}
        onChange={setText}
        {...(tried && !text.trim() ? { errorMessage: t('msg.compose.errors.text') } : {})}
      />
    </ActionDialog>
  );
}

/** Conversation with the insured on the claim file: sent, scheduled and failed messages, newest first. */
export function MessagesPanel({ claim }: { claim: ClaimView }) {
  const { t } = useTranslation('claims');
  const fmt = useFormat();
  const query = useConversation(claim.summary.claimId);
  const [composing, setComposing] = useState(false);

  return (
    <Section
      title={t('msg.title')}
      meta={t('msg.meta')}
      actions={
        <Button
          size="sm"
          onPress={() => {
            setComposing(true);
          }}
        >
          {t('msg.compose.action')}
        </Button>
      }
    >
      <QueryView query={query}>
        {(data) =>
          (data.items ?? []).length === 0 ? (
            <EmptyState
              kind="first-use"
              headingLevel={3}
              illustration={<></>}
              headline={t('msg.emptyTitle')}
              description={t('msg.emptyBody')}
            />
          ) : (
            <ul className={styles.stack} aria-label={t('msg.title')}>
              {(data.items ?? []).map((m: ConversationMessageView) => (
                <li key={m.messageId} className={styles.stack}>
                  <span className={styles.row}>
                    <StatusPill
                      semantic={semantic[m.status]}
                      text={t(`msg.statuses.${m.status}`)}
                    />
                    <span>{t(`msg.channels.${m.channel}`)}</span>
                    <span className={styles.muted}>
                      {m.status === 'SCHEDULED'
                        ? t('msg.scheduledFor', { when: fmt.dateTime(m.scheduledFor) })
                        : fmt.dateTime(m.sentAt ?? m.createdAt)}
                    </span>
                  </span>
                  {m.text ? <p>{m.text}</p> : null}
                  {m.failureReason ? <p className={styles.muted}>{m.failureReason}</p> : null}
                </li>
              ))}
            </ul>
          )
        }
      </QueryView>
      {composing ? (
        <ComposeDialog
          claim={claim}
          onClose={() => {
            setComposing(false);
          }}
        />
      ) : null}
    </Section>
  );
}
