import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import {
  Banner,
  SegmentedControl,
  Select,
  StatusPill,
  TextField,
  announce,
} from '../../design-system';
import { ActionDialog } from '../claims/ActionDialog';
import type { Task } from './api';
import { useQueueName, useTaskTitle } from './parts';
import styles from './Team.module.css';
import { useBulkReassign, useSimulateRouting, type BulkResults, type BulkTarget } from './teamApi';

type Mode = 'USER' | 'QUEUE' | 'RULES';

export interface TeamReassignDialogProps {
  tasks: Task[];
  assignees: string[];
  queues: string[];
  onClose: () => void;
  onDone: () => void;
}

/** Bulk reassign (wrk.Activity.bulkReassign): choose a target or the rules, preview with a dry run, then apply. */
export function TeamReassignDialog({
  tasks,
  assignees,
  queues,
  onClose,
  onDone,
}: TeamReassignDialogProps) {
  const { t } = useTranslation('work');
  const title = useTaskTitle();
  const queueName = useQueueName();
  const bulk = useBulkReassign();
  const { keyFor, release } = useIdempotencyKey();
  const [mode, setMode] = useState<Mode>('USER');
  const [user, setUser] = useState<string | null>(null);
  const [queue, setQueue] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const [preview, setPreview] = useState<BulkResults | null>(null);
  const [applied, setApplied] = useState<BulkResults | null>(null);
  const [formError, setFormError] = useState<string | null>(null);

  const patterns = [...new Set(tasks.map((x) => x.patternCode))].slice(0, 5);
  const simulations = useSimulateRouting(patterns, mode === 'RULES' && !applied);

  const targetOf = (): BulkTarget | null => {
    if (mode === 'RULES') return 'rules';
    const id = mode === 'USER' ? user : queue;
    return id ? { type: mode, id } : null;
  };

  const run = (dryRun: boolean) => {
    const target = targetOf();
    if (!target) {
      setFormError(t('team.reassign.targetRequired'));
      return;
    }
    if (!reason.trim()) {
      setFormError(t('team.reassign.reasonRequired'));
      return;
    }
    setFormError(null);
    const body = { ids: tasks.map((x) => x.id), target, reason: reason.trim(), dryRun };
    bulk.mutate(
      { ...body, key: keyFor(body) },
      {
        onSuccess: (data) => {
          release();
          if (dryRun) setPreview(data);
          else {
            setApplied(data);
            announce(t('team.reassign.done', { count: data.reassigned }));
          }
        },
      },
    );
  };

  const shown = applied ?? preview;
  const byId = new Map(tasks.map((x) => [x.id, x]));
  const reset = () => {
    setPreview(null);
    bulk.reset();
  };

  return (
    <ActionDialog
      title={t('team.reassign.title', { count: tasks.length })}
      lead={t('team.reassign.lead')}
      submitLabel={
        applied
          ? t('team.reassign.close')
          : preview
            ? t('team.reassign.apply', { count: preview.reassigned })
            : t('team.reassign.preview')
      }
      failedTitle={t('team.reassign.failed')}
      isBusy={bulk.isPending}
      error={bulk.error}
      onSubmit={() => {
        if (applied) onDone();
        else run(!preview);
      }}
      onClose={applied ? onDone : onClose}
    >
      {applied ? null : (
        <>
          <SegmentedControl
            label={t('team.reassign.targetKind')}
            value={mode}
            onChange={(v) => {
              setMode(v as Mode);
              reset();
            }}
            options={[
              { id: 'USER', label: t('team.reassign.user') },
              { id: 'QUEUE', label: t('team.reassign.queue') },
              { id: 'RULES', label: t('team.reassign.rules') },
            ]}
          />
          {mode === 'USER' ? (
            <Select
              label={t('team.reassign.userLabel')}
              value={user}
              onChange={(v) => {
                setUser(v);
                reset();
              }}
              options={assignees.map((id) => ({ id, label: id }))}
              isRequired
            />
          ) : null}
          {mode === 'QUEUE' ? (
            <Select
              label={t('team.reassign.queueLabel')}
              value={queue}
              onChange={(v) => {
                setQueue(v);
                reset();
              }}
              options={queues.map((id) => ({ id, label: queueName(id) }))}
              isRequired
            />
          ) : null}
          {mode === 'RULES' ? (
            <section className={styles.simulate} aria-label={t('team.simulate.title')}>
              <h4 className={styles.simulateTitle}>{t('team.simulate.title')}</h4>
              <p className={styles.muted}>{t('team.simulate.lead')}</p>
              {simulations.map((q, i) => {
                const code = patterns[i] ?? '';
                const data = q.data;
                return (
                  <div key={code} className={styles.simulateRow}>
                    <strong>{title({ patternCode: code, title: code })}</strong>
                    {q.isPending ? (
                      <span className={styles.muted}>{t('loading')}</span>
                    ) : q.isError || !data ? (
                      <span className={styles.muted}>{t('team.simulate.failed')}</span>
                    ) : (
                      <>
                        <span>
                          {t('team.simulate.target', {
                            target:
                              data.target?.type === 'QUEUE'
                                ? queueName(data.target.id)
                                : (data.target?.id ?? '—'),
                          })}
                        </span>
                        <span className={styles.muted}>
                          {t('team.simulate.path', {
                            path:
                              (data.rulePath ?? [])
                                .map((s) => `${s.rule}: ${s.outcome}`)
                                .join(' → ') || '—',
                          })}
                        </span>
                        {(data.rejectedCandidates ?? []).length > 0 ? (
                          <span className={styles.muted}>
                            {t('team.simulate.rejected', {
                              list: (data.rejectedCandidates ?? [])
                                .map((c) => `${c.userId} (${c.reason})`)
                                .join(', '),
                            })}
                          </span>
                        ) : null}
                      </>
                    )}
                  </div>
                );
              })}
            </section>
          ) : null}
          <TextField
            label={t('team.reassign.reasonLabel')}
            value={reason}
            onChange={(v) => {
              setReason(v);
              reset();
            }}
            isRequired
            multiline
          />
          {formError ? <Banner variant="warning" live="status" title={formError} /> : null}
        </>
      )}
      {shown ? (
        <section className={styles.results} aria-label={t('team.reassign.results')}>
          <Banner
            variant={shown.failed > 0 ? 'warning' : 'info'}
            live="status"
            title={t(applied ? 'team.reassign.summaryApplied' : 'team.reassign.summaryPreview', {
              reassigned: shown.reassigned,
              failed: shown.failed,
            })}
          />
          <ul className={styles.resultList}>
            {shown.results.map((r) => {
              const task = byId.get(r.id);
              return (
                <li key={r.id} className={styles.resultRow}>
                  <span>
                    <span className="ds-mono">{task?.number ?? r.id.slice(0, 8)}</span>{' '}
                    {task ? title(task) : null}
                  </span>
                  <span className={styles.resultOutcome}>
                    <StatusPill
                      semantic={r.outcome === 'REASSIGNED' ? 'success' : 'warning'}
                      text={t(`team.reassign.outcome.${r.outcome}`)}
                      announceChanges={false}
                    />
                    <span className={styles.muted}>
                      {r.outcome === 'REASSIGNED'
                        ? (r.assignee?.id ?? '')
                        : (r.detail ?? r.code ?? '')}
                    </span>
                  </span>
                </li>
              );
            })}
          </ul>
        </section>
      ) : null}
    </ActionDialog>
  );
}
