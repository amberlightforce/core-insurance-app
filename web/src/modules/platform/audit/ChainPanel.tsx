import { parseDate, today } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Banner, Button, DatePicker, StatusPill, announce } from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import staff from '../../staff/staff.module.css';
import styles from './Audit.module.css';
import {
  daysInRange,
  maxExportDays,
  maxVerifyDays,
  saveTextFile,
  useExportAudit,
  useVerifyChain,
  type AuditFilters,
} from './api';

const utcToday = () => today('UTC');

/** «Verify chain»: re-computes the hash chain of each UTC day and shows OK or broken per date. */
export function VerifyChain() {
  const { t } = useTranslation('platform');
  const { keyFor, release } = useIdempotencyKey();
  const [from, setFrom] = useState(() => utcToday().subtract({ days: 6 }).toString());
  const [to, setTo] = useState(() => utcToday().toString());
  const verify = useVerifyChain();
  const span = daysInRange(from, to);
  const invalid = span === 0 || span > maxVerifyDays;
  const result = verify.data;
  const broken = result?.days.filter((d) => !d.isValid) ?? [];

  const run = () => {
    if (invalid) return;
    const body = { from, to };
    verify.mutate(
      { ...body, key: keyFor(body) },
      {
        onSuccess: (r) => {
          release();
          announce(t(r.allValid ? 'audit.verify.allOk' : 'audit.verify.brokenTitle'));
        },
      },
    );
  };

  return (
    <div className={staff.stack}>
      <p className={staff.muted}>{t('audit.verify.lead', { max: maxVerifyDays })}</p>
      <div className={staff.row}>
        <DatePicker
          label={t('audit.verify.from')}
          value={parseDate(from)}
          onChange={(v) => {
            if (v) setFrom(v.toString());
          }}
        />
        <DatePicker
          label={t('audit.verify.to')}
          value={parseDate(to)}
          onChange={(v) => {
            if (v) setTo(v.toString());
          }}
        />
        <Button variant="secondary" isLoading={verify.isPending} isDisabled={invalid} onPress={run}>
          {t('audit.verify.run')}
        </Button>
      </div>
      {invalid ? (
        <p className={staff.muted} role="status">
          {t(span === 0 ? 'audit.verify.reversed' : 'audit.verify.tooWide', { max: maxVerifyDays })}
        </p>
      ) : null}
      {verify.isError ? (
        <ProblemBanner error={verify.error} title={t('audit.verify.failed')} />
      ) : null}
      {result && !result.allValid ? (
        <Banner variant="danger" title={t('audit.verify.brokenTitle')}>
          {t('audit.verify.brokenBody', { count: broken.length })}
        </Banner>
      ) : null}
      {result?.allValid ? (
        <Banner variant="success" title={t('audit.verify.allOk')}>
          {t('audit.verify.allOkBody', { count: result.days.length })}
        </Banner>
      ) : null}
      {result ? (
        <ul className={styles.days} aria-label={t('audit.verify.results')}>
          {result.days.map((d) => (
            <li key={d.chainDate} className={styles.day}>
              <code>{d.chainDate}</code>
              <StatusPill
                semantic={d.isValid ? 'success' : 'breached'}
                text={t(d.isValid ? 'audit.verify.ok' : 'audit.verify.broken')}
                announceChanges={false}
              />
              <span className={staff.muted}>
                {t('audit.verify.records', { count: d.records })}
                {!d.isValid && d.brokenAtSequence != null
                  ? ` · ${t('audit.verify.brokenAt', { sequence: d.brokenAtSequence })}`
                  : ''}
                {!d.isValid && d.problem ? ` · ${d.problem}` : ''}
              </span>
            </li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}

function exportProblem(filters: AuditFilters): 'needRange' | 'reversed' | 'tooWide' | null {
  if (!filters.from || !filters.to) return 'needRange';
  const span = daysInRange(filters.from, filters.to);
  if (span === 0) return 'reversed';
  return span > maxExportDays ? 'tooWide' : null;
}

/** «Export CSV» of the applied filters: needs a date range of at most 92 days; the CSV is capped at 5000 rows. */
export function ExportCsv({ filters }: { filters: AuditFilters }) {
  const { t } = useTranslation('platform');
  const { keyFor, release } = useIdempotencyKey();
  const exporter = useExportAudit();
  const [saved, setSaved] = useState<{ rows: number; truncated: boolean } | null>(null);
  const problem = exportProblem(filters);

  const run = () => {
    if (problem) return;
    setSaved(null);
    exporter.mutate(
      { filters, key: keyFor(filters) },
      {
        onSuccess: (r) => {
          release();
          if (saveTextFile(r.fileName, r.contentType, r.csv)) {
            setSaved({ rows: r.rowCount, truncated: r.truncated });
            announce(t('audit.export.done', { count: r.rowCount }));
          }
        },
      },
    );
  };

  return (
    <div className={staff.stack}>
      <p className={staff.muted}>{t('audit.export.lead', { max: maxExportDays })}</p>
      <div className={staff.actions}>
        <Button
          variant="secondary"
          isLoading={exporter.isPending}
          isDisabled={problem !== null}
          onPress={run}
        >
          {t('audit.export.run')}
        </Button>
      </div>
      {problem ? (
        <p className={staff.muted} role="status">
          {t(`audit.export.${problem}`, { max: maxExportDays })}
        </p>
      ) : null}
      {exporter.isError ? (
        <ProblemBanner error={exporter.error} title={t('audit.export.failed')} />
      ) : null}
      {saved ? (
        <Banner
          variant={saved.truncated ? 'warning' : 'success'}
          title={t('audit.export.done', { count: saved.rows })}
        >
          {saved.truncated ? t('audit.export.truncated') : t('audit.export.doneBody')}
        </Banner>
      ) : null}
    </div>
  );
}
