import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';

import type { ChangeSetEditEntry, ChangeSetFinding } from '../../../api/types';
import { Banner, Button, EmptyState, LoadingState, StatusPill, cx } from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { useFormat } from '../../staff/useFormat';
import { useBaseSource } from './api';
import styles from './authoring.module.css';
import { diffDefinitions, type DiffEntry } from './diff';
import { findingText } from './findingText';
import type { Json } from './pointer';

export function FindingsPanel({
  findings,
  onSelect,
}: {
  findings: ChangeSetFinding[];
  onSelect: (path: string) => void;
}) {
  const { t } = useTranslation('products');
  if (findings.length === 0) {
    return <Banner variant="success" title={t('authoring.lint.clean')} />;
  }
  return (
    <div className={styles.form}>
      <Banner variant="danger" title={t('authoring.lint.count', { count: findings.length })}>
        <p>{t('authoring.lint.blocks')}</p>
      </Banner>
      <ul className={styles.findings}>
        {findings.map((f, i) => (
          <li key={`${f.code}-${f.path}-${String(i)}`} className={styles.finding}>
            <div className={styles.entryRow}>
              <code>{f.code}</code>
              <Button
                variant="link"
                size="sm"
                onPress={() => {
                  onSelect(f.path);
                }}
              >
                {t('authoring.lint.go')}
              </Button>
            </div>
            <span>{findingText(t, f)}</span>
            <span className="ds-caption">{f.message}</span>
            <span className={styles.path}>{f.path}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}

export function HistoryPanel({
  history,
  canRevert,
  busyId,
  onRevert,
}: {
  history: ChangeSetEditEntry[];
  canRevert: boolean;
  busyId: string | null;
  onRevert: (editId: string) => void;
}) {
  const { t } = useTranslation('products');
  const fmt = useFormat();
  if (history.length === 0) {
    return <EmptyState kind="first-use" headingLevel={3} headline={t('authoring.history.empty')} />;
  }
  return (
    <ol className={styles.history} aria-label={t('authoring.history.label')}>
      {[...history]
        .sort((a, b) => b.seq - a.seq)
        .map((e) => (
          <li key={e.editId} className={styles.entry}>
            <div className={styles.entryRow}>
              <span>
                <strong>#{e.seq}</strong>{' '}
                <StatusPill semantic="info" text={e.op} announceChanges={false} />
              </span>
              {canRevert ? (
                <Button
                  variant="secondary"
                  size="sm"
                  isLoading={busyId === e.editId}
                  isDisabled={busyId !== null}
                  onPress={() => {
                    onRevert(e.editId);
                  }}
                >
                  {t('authoring.history.revert')}
                </Button>
              ) : null}
            </div>
            <span className={styles.path}>{e.path}</span>
            <span className="ds-caption">
              {e.actor} · {fmt.dateTime(e.at)}
            </span>
          </li>
        ))}
    </ol>
  );
}

function Entry({ e, onSelect }: { e: DiffEntry; onSelect: (path: string) => void }) {
  const { t } = useTranslation('products');
  return (
    <li className={styles.entry}>
      <div className={styles.entryRow}>
        <StatusPill
          semantic={e.class === 'ADDED' ? 'success' : e.class === 'REMOVED' ? 'error' : 'info'}
          text={t(`authoring.diff.class.${e.class}`)}
          announceChanges={false}
        />
        <Button
          variant="link"
          size="sm"
          onPress={() => {
            onSelect(e.path);
          }}
        >
          {t('authoring.lint.go')}
        </Button>
      </div>
      <span className={styles.path}>{e.path}</span>
      {e.before !== undefined ? (
        <span className={cx(styles.value, styles.removed)}>− {e.before}</span>
      ) : null}
      {e.after !== undefined ? (
        <span className={cx(styles.value, styles.added)}>+ {e.after}</span>
      ) : null}
    </li>
  );
}

/** The draft against its base version: item-level changes by area (the base is the exported JSON of the Locked version). */
export function DiffPanel({
  product,
  baseVersion,
  draft,
  onSelect,
}: {
  product: string;
  baseVersion: string;
  draft: Json;
  onSelect: (path: string) => void;
}) {
  const { t } = useTranslation('products');
  const base = useBaseSource(product, baseVersion);
  const groups = useMemo(() => {
    if (!base.data) return null;
    try {
      return diffDefinitions(JSON.parse(base.data.source) as Json, draft);
    } catch {
      return null;
    }
  }, [base.data, draft]);
  if (base.isPending) return <LoadingState immediate>{t('authoring.diff.loading')}</LoadingState>;
  if (base.isError) return <ProblemBanner error={base.error} title={t('authoring.diff.failed')} />;
  if (!groups) return <Banner variant="danger" title={t('authoring.diff.failed')} />;
  const total = groups.reduce((n, g) => n + g.entries.length, 0);
  if (total === 0) {
    return (
      <EmptyState
        kind="first-use"
        headingLevel={3}
        headline={t('authoring.diff.none', { version: baseVersion })}
      />
    );
  }
  return (
    <div className={styles.form}>
      <p className="ds-caption">
        {t('authoring.diff.summary', { count: total, version: baseVersion })}
      </p>
      {groups.map((g) => (
        <section key={g.area} aria-label={g.area}>
          <h3 className={styles.groupTitle}>
            {t(`authoring.diff.area.${g.area}`, { defaultValue: g.area })}
          </h3>
          <ul className={styles.diffList}>
            {g.entries.map((e) => (
              <Entry key={`${e.path}-${e.class}`} e={e} onSelect={onSelect} />
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}
