import { useTranslation } from 'react-i18next';

import { Drawer } from '../../design-system';
import { ProblemBanner } from '../staff/ProblemBanner';
import styles from '../staff/staff.module.css';
import { useFormat } from '../staff/useFormat';
import { useLineage, type MartFigure } from './martApi';

/** Where a figure came from (dat.Lineage.trace): the run, the conformed rows it summed and their raw event ids. */
export function LineageDrawer({
  runId,
  figure,
  onClose,
}: {
  runId: string;
  figure: MartFigure;
  onClose: () => void;
}) {
  const { t } = useTranslation('reports');
  const fmt = useFormat();
  const query = useLineage(runId, figure.key);
  const ref = query.data?.sourceRecordsRef;
  const sources = query.data?.graph.nodes.filter((n) => n.type === 'source') ?? [];
  return (
    <Drawer
      isOpen
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      title={t('lineage.title')}
      width={400}
      status={query.isPending ? 'loading' : 'ready'}
    >
      <div className={styles.stack}>
        <p className={styles.muted}>
          {figure.metric} · {figure.productCode || '—'} · {figure.month || '—'}
        </p>
        {query.isError ? <ProblemBanner error={query.error} title={t('lineage.failed')} /> : null}
        {ref ? (
          <>
            <p>{t('lineage.counts', { traced: ref.tracedCount, total: ref.sourceCount })}</p>
            {!ref.complete ? <p className={styles.muted}>{t('lineage.incomplete')}</p> : null}
            <h3 className="ds-h4">{t('lineage.sources')}</h3>
            <ul aria-label={t('lineage.sources')}>
              {sources.map((n) => (
                <li key={n.id}>
                  {n.label} · {t('lineage.rows', { count: n.rows ?? 0 })}
                </li>
              ))}
            </ul>
            <h3 className="ds-h4">{t('lineage.events')}</h3>
            {ref.rawEvents.length === 0 ? (
              <p className={styles.muted}>{t('lineage.noEvents')}</p>
            ) : (
              <ul aria-label={t('lineage.events')}>
                {ref.rawEvents.map((e) => (
                  <li key={e.eventId}>
                    <code>{e.eventId}</code>
                    <br />
                    <span className={styles.muted}>
                      {e.registry} · {e.producer} · {fmt.dateTime(e.occurredAt)}
                    </span>
                  </li>
                ))}
              </ul>
            )}
            {ref.adjustments && ref.adjustments.length > 0 ? (
              <>
                <h3 className="ds-h4">{t('adjust.list')}</h3>
                <ul aria-label={t('adjust.list')}>
                  {ref.adjustments.map((a) => (
                    <li key={a.adjustmentId}>
                      {fmt.money({ amount: String(a.amount), currency: a.currency })} · {a.reason}
                    </li>
                  ))}
                </ul>
              </>
            ) : null}
          </>
        ) : null}
      </div>
    </Drawer>
  );
}
