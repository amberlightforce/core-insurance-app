import { useTranslation } from 'react-i18next';

import { Drawer, KeyValueList } from '../../../design-system';
import staff from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import styles from './Audit.module.css';
import { parseChanges, valueText, type AuditItem } from './api';
import { OutcomePill } from './parts';

/** One audit record: who did what to which object, the before/after of each field and the chain position. */
export function AuditDrawer({ item, onClose }: { item: AuditItem; onClose: () => void }) {
  const { t } = useTranslation('platform');
  const fmt = useFormat();
  const changes = parseChanges(item.changes);
  const object = [item.objectType, item.objectNumber ?? item.objectId].filter(Boolean).join(' ');

  return (
    <Drawer
      isOpen
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      title={t('audit.drawer.title')}
      width={400}
      isModal
    >
      <div className={staff.stack}>
        <KeyValueList
          aria-label={t('audit.drawer.title')}
          items={[
            {
              id: 'at',
              label: t('audit.columns.occurredAt'),
              value: fmt.dateTime(item.occurredAt),
            },
            { id: 'op', label: t('audit.columns.action'), value: item.operation, kind: 'mono' },
            {
              id: 'outcome',
              label: t('audit.columns.outcome'),
              value: <OutcomePill outcome={item.outcome} />,
            },
            ...(item.errorCode
              ? [
                  {
                    id: 'err',
                    label: t('audit.drawer.errorCode'),
                    value: item.errorCode,
                    kind: 'mono' as const,
                  },
                ]
              : []),
            {
              id: 'actor',
              label: t('audit.columns.actor'),
              value: `${item.actorId} (${item.actorKind})`,
            },
            ...(item.onBehalfOf
              ? [{ id: 'obo', label: t('audit.drawer.onBehalfOf'), value: item.onBehalfOf }]
              : []),
            ...(item.roles && item.roles.length > 0
              ? [{ id: 'roles', label: t('audit.drawer.roles'), value: item.roles.join(', ') }]
              : []),
            { id: 'object', label: t('audit.columns.object'), value: object || '—' },
            ...(item.reason
              ? [{ id: 'reason', label: t('audit.drawer.reason'), value: item.reason }]
              : []),
            ...(item.channel
              ? [{ id: 'channel', label: t('audit.drawer.channel'), value: item.channel }]
              : []),
            {
              id: 'corr',
              label: t('audit.columns.correlationId'),
              value: item.correlationId,
              kind: 'mono',
            },
            {
              id: 'chain',
              label: t('audit.drawer.chain'),
              value: `${item.chainDate} #${String(item.sequence)}`,
              kind: 'mono',
            },
            { id: 'hash', label: t('audit.drawer.hash'), value: item.hash, kind: 'mono' },
          ]}
        />
        <h3 className="ds-h4">{t('audit.drawer.changes')}</h3>
        {changes.length === 0 ? (
          <p className={staff.muted}>{t('audit.drawer.noChanges')}</p>
        ) : (
          <div className={staff.scroll}>
            <table className={styles.changes}>
              <caption className={styles.srOnly}>{t('audit.drawer.changes')}</caption>
              <thead>
                <tr>
                  <th scope="col">{t('audit.drawer.field')}</th>
                  <th scope="col">{t('audit.drawer.before')}</th>
                  <th scope="col">{t('audit.drawer.after')}</th>
                </tr>
              </thead>
              <tbody>
                {changes.map((c, i) => (
                  <tr key={`${c.field}-${String(i)}`}>
                    <th scope="row">
                      <code>{c.field}</code>
                    </th>
                    {c.masked ? (
                      <td colSpan={2} className={staff.muted}>
                        {t('audit.drawer.masked', { class: c.pdClass ?? 'P2' })}
                      </td>
                    ) : (
                      <>
                        <td className={styles.before}>{valueText(c.before)}</td>
                        <td className={styles.after}>{valueText(c.after)}</td>
                      </>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </Drawer>
  );
}
