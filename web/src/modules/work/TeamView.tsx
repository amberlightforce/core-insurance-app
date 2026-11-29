import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  Banner,
  Button,
  Checkbox,
  EmptyState,
  SegmentedControl,
  announce,
} from '../../design-system';
import { LinkButton } from '../staff/LinkButton';
import { QueryView } from '../staff/QueryView';
import { useFormat } from '../staff/useFormat';
import { useTeamSummary, type Task, type TeamQueueSummary } from './api';
import { useQueueName, useTaskTitle } from './parts';
import { TaskFlags } from './TaskFlags';
import styles from './Team.module.css';
import { TeamReassignDialog } from './TeamReassignDialog';
import { useTeamTasks } from './teamApi';

const MAX_SELECTION = 100;

function Stat({ label, value, tone }: { label: string; value: number; tone?: 'danger' | 'warn' }) {
  return (
    <div className={styles.stat} data-tone={tone}>
      <span className={styles.statValue}>{value}</span>
      <span className={styles.statLabel}>{label}</span>
    </div>
  );
}

/** One queue lane: its counts and the workload of each assignee as a bar (open, with the breached share). */
function QueueLane({
  lane,
  active,
  onToggle,
}: {
  lane: TeamQueueSummary;
  active: boolean;
  onToggle: () => void;
}) {
  const { t } = useTranslation('work');
  const queueName = useQueueName();
  const max = Math.max(1, ...lane.assignees.map((a) => a.open));
  return (
    <article className={styles.lane} data-active={active || undefined} data-testid="team-lane">
      <header className={styles.laneHead}>
        <h4 className={styles.laneTitle}>{queueName(lane.queueCode)}</h4>
        <Button variant={active ? 'primary' : 'secondary'} size="sm" onPress={onToggle}>
          {active ? t('team.lane.showAll') : t('team.lane.show')}
        </Button>
      </header>
      <div className={styles.laneCounts}>
        <span>
          {t('team.stat.open')}: <strong>{lane.open}</strong>
        </span>
        <span>
          {t('team.stat.dueToday')}: <strong>{lane.dueToday}</strong>
        </span>
        <span data-tone={lane.breached > 0 ? 'danger' : undefined}>
          {t('team.stat.breached')}: <strong>{lane.breached}</strong>
        </span>
        <span>
          {t('team.stat.unassigned')}: <strong>{lane.unassigned}</strong>
        </span>
      </div>
      {lane.assignees.length === 0 && lane.open === 0 ? null : lane.assignees.length === 0 ? (
        <p className={styles.muted}>{t('team.lane.noAssignees')}</p>
      ) : (
        <ul className={styles.workload} aria-label={t('team.lane.workload')}>
          {lane.assignees.map((a) => (
            <li key={a.userId} className={styles.workRow}>
              <span className={styles.workName}>{a.userId}</span>
              <span
                className={styles.bar}
                role="img"
                aria-label={t('team.lane.barLabel', { open: a.open, breached: a.breached })}
              >
                <span
                  className={styles.barOpen}
                  style={{ width: `${String((a.open / max) * 100)}%` }}
                >
                  <span
                    className={styles.barBreached}
                    style={{ width: `${String(a.open ? (a.breached / a.open) * 100 : 0)}%` }}
                  />
                </span>
              </span>
              <span className={styles.workCount}>
                {a.open}
                {a.breached > 0 ? <em className={styles.workBreached}> · {a.breached}</em> : null}
              </span>
            </li>
          ))}
        </ul>
      )}
    </article>
  );
}

function TeamTasks({
  queue,
  assignees,
  queues,
}: {
  queue: string | undefined;
  assignees: string[];
  queues: string[];
}) {
  const { t } = useTranslation('work');
  const fmt = useFormat();
  const title = useTaskTitle();
  const queueName = useQueueName();
  const [lane, setLane] = useState<'all' | 'breached'>('all');
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [dialog, setDialog] = useState(false);
  const query = useTeamTasks(queue, lane === 'breached');

  const toggle = (id: string, on: boolean) => {
    setSelected((prev) => {
      const next = new Set(prev);
      if (on) next.add(id);
      else next.delete(id);
      return next;
    });
  };

  return (
    <QueryView query={query}>
      {({ tasks }) => {
        const chosen = tasks.filter((x) => selected.has(x.id));
        const allOn = tasks.length > 0 && chosen.length === Math.min(tasks.length, MAX_SELECTION);
        return (
          <div className={styles.tasks}>
            <div className={styles.toolbar}>
              <SegmentedControl
                aria-label={t('team.laneFilter')}
                value={lane}
                onChange={(v) => {
                  setLane(v as 'all' | 'breached');
                  setSelected(new Set());
                }}
                options={[
                  { id: 'all', label: t('team.laneAll') },
                  { id: 'breached', label: t('team.laneBreached') },
                ]}
              />
              <Checkbox
                isSelected={allOn}
                isIndeterminate={chosen.length > 0 && !allOn}
                isDisabled={tasks.length === 0}
                onChange={(on) => {
                  setSelected(
                    on ? new Set(tasks.slice(0, MAX_SELECTION).map((x) => x.id)) : new Set(),
                  );
                }}
              >
                {t('team.selectAll')}
              </Checkbox>
              <Button
                variant="primary"
                isDisabled={chosen.length === 0}
                onPress={() => {
                  setDialog(true);
                }}
              >
                {t('team.reassign.open', { count: chosen.length })}
              </Button>
            </div>
            {chosen.length >= MAX_SELECTION ? (
              <Banner variant="info" title={t('team.limit', { max: MAX_SELECTION })} />
            ) : null}
            {tasks.length === 0 ? (
              <EmptyState
                kind="done"
                headingLevel={4}
                headline={t('tabs.empty.team.title')}
                description={t('tabs.empty.team.body')}
              />
            ) : (
              <ul className={styles.taskList} aria-label={t('tabs.team')}>
                {tasks.map((task: Task) => (
                  <li key={task.id} className={styles.taskRow} data-testid="team-task">
                    <Checkbox
                      isSelected={selected.has(task.id)}
                      isDisabled={!selected.has(task.id) && chosen.length >= MAX_SELECTION}
                      onChange={(on) => {
                        toggle(task.id, on);
                      }}
                    >
                      <span className={styles.taskTitle}>
                        {title(task)}
                        <TaskFlags task={task} />
                      </span>
                    </Checkbox>
                    <span className={styles.taskMeta}>
                      <span className="ds-mono">{task.number}</span>
                      <span>{queueName(task.queueCode)}</span>
                      <span>
                        {task.assignee.type === 'QUEUE' ? t('task.unassigned') : task.assignee.id}
                      </span>
                      {task.targetAt ? (
                        <span>{t('task.due', { date: fmt.dateTime(task.targetAt) })}</span>
                      ) : null}
                    </span>
                    <LinkButton to={`/work/tasks/${task.id}`}>{t('task.open')}</LinkButton>
                  </li>
                ))}
              </ul>
            )}
            {query.hasNextPage ? (
              <Button
                variant="secondary"
                isLoading={query.isFetchingNextPage}
                onPress={() => {
                  void query.fetchNextPage();
                }}
              >
                {t('showMore')}
              </Button>
            ) : null}
            {dialog ? (
              <TeamReassignDialog
                tasks={chosen}
                assignees={assignees}
                queues={queues}
                onClose={() => {
                  setDialog(false);
                }}
                onDone={() => {
                  setDialog(false);
                  setSelected(new Set());
                  announce(t('team.reassign.closed'));
                }}
              />
            ) : null}
          </div>
        );
      }}
    </QueryView>
  );
}

/** Supervisor view of the team tab: counts and workload per queue and assignee, breached lane, bulk reassign. */
export function TeamView() {
  const { t } = useTranslation('work');
  const summary = useTeamSummary();
  const [queue, setQueue] = useState<string | undefined>(undefined);
  return (
    <QueryView query={summary}>
      {(data) => {
        const assignees = [
          ...new Set(data.queues.flatMap((q) => q.assignees.map((a) => a.userId))),
        ].sort();
        return (
          <div className={styles.team}>
            <div className={styles.stats} role="group" aria-label={t('team.summary')}>
              <Stat label={t('team.stat.open')} value={data.totals.open} />
              <Stat label={t('team.stat.dueToday')} value={data.totals.dueToday} tone="warn" />
              <Stat label={t('team.stat.breached')} value={data.totals.breached} tone="danger" />
              <Stat label={t('team.stat.unassigned')} value={data.totals.unassigned} />
            </div>
            <div className={styles.lanes}>
              {data.queues.map((lane) => (
                <QueueLane
                  key={lane.queueCode}
                  lane={lane}
                  active={queue === lane.queueCode}
                  onToggle={() => {
                    setQueue(queue === lane.queueCode ? undefined : lane.queueCode);
                  }}
                />
              ))}
            </div>
            <TeamTasks
              key={queue ?? 'all'}
              queue={queue}
              assignees={assignees}
              queues={data.queues.map((q) => q.queueCode)}
            />
          </div>
        );
      }}
    </QueryView>
  );
}
