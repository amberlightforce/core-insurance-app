import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Button, Select, StatusPill, TextField } from '../../design-system';
import { useIdempotencyKey } from '../../api/idempotency';
import { PageHeader, Section } from '../staff/PageHeader';
import { ProblemBanner } from '../staff/ProblemBanner';
import staff from '../staff/staff.module.css';
import {
  isHash,
  useImportTable,
  useTableDiff,
  useValidateTable,
  type TableDiff,
  type TableFinding,
  type TableValidation,
} from './api';
import { DataStatusPill, Hash } from './parts';
import { buildMapping } from './importMapping';
import styles from './Rating.module.css';

const sampleCsv = 'id,coverageCode,displacement,value\nB1,"MTPL","[0..1199]",110.00\n';

/** Rate-table import (BO-RAT-05): upload CSV, validate with every finding, import, then read the cell-level diff. */
export function ImportPage() {
  const { t } = useTranslation('rating');
  const [csv, setCsv] = useState('');
  const [fileName, setFileName] = useState('');
  const [form, setForm] = useState({
    code: '',
    version: '',
    effectiveFrom: '',
    hitPolicy: 'First',
    dataStatus: 'ILLUSTRATIVE_TEST_DATA',
    inputs: 'coverageCode:string:coverage\ndisplacement:int:engineCc',
    outputs: 'value:decimal',
  });
  const [compareTo, setCompareTo] = useState('');
  const set = (key: keyof typeof form) => (value: string) => {
    setForm((f) => ({ ...f, [key]: value }));
  };
  const validate = useValidateTable();
  const importer = useImportTable();
  const { keyFor, release } = useIdempotencyKey();

  const input = { csv, mapping: buildMapping(form) };
  const ready = csv.trim().length > 0 && form.code.trim().length > 0;
  const report = validate.data?.validationReport;
  const imported = importer.data;
  const newHash = imported?.tableVersion?.hash ?? '';
  const pairDiff = useTableDiff(compareTo.trim(), newHash);

  const importBlock = !ready
    ? t('import.needInput')
    : report && !report.valid
      ? t('import.fixErrors')
      : !report
        ? t('import.validateFirst')
        : undefined;

  const onFile = async (file: File | undefined) => {
    if (!file) return;
    setFileName(file.name);
    setCsv(await file.text());
    validate.reset();
    importer.reset();
  };

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('import.title')}
        description={t('import.lead')}
      />

      <Section title={t('import.step1')} family="brand">
        <div className={staff.stack}>
          <div className={styles.file}>
            <label htmlFor="rating-csv-file">{t('import.file')}</label>
            <input
              id="rating-csv-file"
              type="file"
              accept=".csv,text/csv"
              onChange={(e) => void onFile(e.target.files?.[0])}
            />
            {fileName ? <span className="ds-caption">{fileName}</span> : null}
          </div>
          <TextField
            label={t('import.csv')}
            value={csv}
            onChange={(v) => {
              setCsv(v);
              validate.reset();
              importer.reset();
            }}
            multiline
            minRows={4}
            maxRows={10}
            spellCheck={false}
            placeholder={sampleCsv}
          />
          <div className={styles.filters}>
            <TextField label={t('import.code')} value={form.code} onChange={set('code')} />
            <TextField label={t('import.version')} value={form.version} onChange={set('version')} />
            <TextField
              label={t('import.effectiveFrom')}
              placeholder="YYYY-MM-DD"
              value={form.effectiveFrom}
              onChange={set('effectiveFrom')}
            />
            <Select
              label={t('import.hitPolicy')}
              options={[
                { id: 'First', label: 'First' },
                { id: 'Unique', label: 'Unique' },
              ]}
              value={form.hitPolicy}
              onChange={(v) => {
                if (v) set('hitPolicy')(v);
              }}
            />
            <Select
              label={t('import.dataStatus')}
              options={[
                { id: 'ILLUSTRATIVE_TEST_DATA', label: t('dataStatus.illustrative') },
                { id: 'APPROVED', label: t('dataStatus.approved') },
              ]}
              value={form.dataStatus}
              onChange={(v) => {
                if (v) set('dataStatus')(v);
              }}
            />
          </div>
          <TextField
            label={t('import.inputs')}
            value={form.inputs}
            onChange={set('inputs')}
            multiline
            minRows={2}
            spellCheck={false}
          />
          <TextField
            label={t('import.outputs')}
            value={form.outputs}
            onChange={set('outputs')}
            multiline
            minRows={1}
            spellCheck={false}
          />
          <p className="ds-caption">{t('import.mappingHelp')}</p>
        </div>
      </Section>

      <Section
        title={t('import.step2')}
        family="warning"
        actions={
          <Button
            variant="secondary"
            isLoading={validate.isPending}
            {...(ready ? {} : { disabledReason: t('import.needInput') })}
            onPress={() => {
              validate.mutate(input);
            }}
          >
            {t('import.validate')}
          </Button>
        }
      >
        {validate.isError ? (
          <ProblemBanner error={validate.error} title={t('import.validateFailed')} />
        ) : null}
        {report ? (
          <Findings data={validate.data} />
        ) : (
          <p className="ds-caption">{t('import.validateHint')}</p>
        )}
      </Section>

      <Section
        title={t('import.step3')}
        family="success"
        actions={
          <Button
            variant="primary"
            isLoading={importer.isPending}
            {...(importBlock ? { disabledReason: importBlock } : {})}
            onPress={() => {
              importer.mutate(
                { input, key: keyFor(input) },
                {
                  onSuccess: () => {
                    release();
                  },
                },
              );
            }}
          >
            {t('import.run')}
          </Button>
        }
      >
        {importer.isError ? (
          <ProblemBanner error={importer.error} title={t('import.importFailed')} />
        ) : null}
        {imported?.tableVersion ? (
          <div className={staff.stack} role="status">
            <p>
              <strong>
                {imported.tableVersion.created ? t('import.created') : t('import.unchanged')}
              </strong>{' '}
              {imported.tableVersion.code} v{imported.tableVersion.version} ·{' '}
              {t('import.rules', { count: imported.tableVersion.ruleCount ?? 0 })}{' '}
              <DataStatusPill dataStatus={imported.tableVersion.dataStatus} />
            </p>
            {newHash ? <Hash value={newHash} /> : null}
            <DiffView diff={imported.diff ?? null} />
            <TextField
              label={t('import.compareTo')}
              value={compareTo}
              onChange={setCompareTo}
              spellCheck={false}
              errorMessage={
                compareTo.trim() && !isHash(compareTo) ? t('list.worksheet.invalid') : undefined
              }
            />
            {pairDiff.data ? <DiffView diff={pairDiff.data.diff} /> : null}
            {pairDiff.isError ? (
              <ProblemBanner error={pairDiff.error} title={t('import.diffFailed')} />
            ) : null}
          </div>
        ) : (
          <p className="ds-caption">{t('import.runHint')}</p>
        )}
      </Section>
    </div>
  );
}

function Findings({ data }: { data: TableValidation | undefined }) {
  const { t } = useTranslation('rating');
  const report = data?.validationReport;
  if (!report) return null;
  const rows: TableFinding[] = [...report.errors, ...report.warnings];
  return (
    <div className={staff.stack}>
      <p role="status">
        {report.valid ? (
          <StatusPill semantic="success" text={t('import.valid')} />
        ) : (
          <StatusPill semantic="error" text={t('import.invalid')} />
        )}{' '}
        {t('import.counts', { errors: report.errors.length, warnings: report.warnings.length })}
      </p>
      {rows.length === 0 ? null : (
        <ul className={styles.findings} aria-label={t('import.findings')}>
          {rows.map((f, i) => (
            <li key={`${f.code}-${String(f.row ?? '')}-${String(i)}`}>
              <StatusPill
                semantic={f.severity === 'ERROR' ? 'error' : 'warning'}
                text={f.severity === 'ERROR' ? t('import.error') : t('import.warning')}
              />
              <span className="ds-mono">{f.code}</span>
              {f.row ? <span className="ds-caption">{t('import.row', { row: f.row })}</span> : null}
              {f.column ? <span className="ds-caption">{f.column}</span> : null}
              <span>{f.message}</span>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function DiffView({ diff }: { diff: TableDiff | null }) {
  const { t } = useTranslation('rating');
  if (!diff) return <p className="ds-caption">{t('import.noDiff')}</p>;
  if (diff.identical) return <p className="ds-caption">{t('import.identical')}</p>;
  const cells = diff.changedCells ?? [];
  return (
    <div className={staff.stack}>
      <p>
        {t('import.diffSummary', {
          added: diff.addedRules?.length ?? 0,
          removed: diff.removedRules?.length ?? 0,
          changed: cells.length,
        })}
      </p>
      {cells.length > 0 ? (
        <div className={styles.scroll}>
          <table className={styles.plain} aria-label={t('import.diff')}>
            <thead>
              <tr>
                <th scope="col">{t('import.diffRule')}</th>
                <th scope="col">{t('import.diffColumn')}</th>
                <th scope="col">{t('import.diffFrom')}</th>
                <th scope="col">{t('import.diffTo')}</th>
              </tr>
            </thead>
            <tbody>
              {cells.map((c, i) => (
                <tr key={`${c.rule ?? ''}-${c.column ?? ''}-${String(i)}`}>
                  <th scope="row">{c.rule ?? '—'}</th>
                  <td>{c.column ?? '—'}</td>
                  <td>{show(c.from)}</td>
                  <td>{show(c.to)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : null}
    </div>
  );
}

const show = (v: unknown): string =>
  v === undefined || v === null ? '—' : typeof v === 'string' ? v : JSON.stringify(v);
