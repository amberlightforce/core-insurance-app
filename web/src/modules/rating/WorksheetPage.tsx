import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';

import { Button, KeyValueList, StatusPill, TextField, cx } from '../../design-system';
import { PageHeader, Section } from '../staff/PageHeader';
import { ProblemBanner } from '../staff/ProblemBanner';
import { QueryView } from '../staff/QueryView';
import staff from '../staff/staff.module.css';
import { useFormat } from '../staff/useFormat';
import { saveText, useAttach, useExport, useReperform, useWorksheet, type Worksheet } from './api';
import { CommandDialog, DataStatusPill, Hash } from './parts';
import styles from './Rating.module.css';

const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** Worksheet viewer (BO-RAT-02): inputs, step trace per charge, taxes, totals; reperform, export, attach. */
export function WorksheetPage() {
  const { id = '' } = useParams();
  const { t } = useTranslation('rating');
  const query = useWorksheet(id);
  return (
    <div className={staff.page}>
      <QueryView query={query} notFoundMessage={t('worksheet.notFound')}>
        {(data) => <WorksheetView id={id} sheet={data.worksheet} />}
      </QueryView>
    </div>
  );
}

function WorksheetView({ id, sheet }: { id: string; sheet: Worksheet }) {
  const { t, i18n } = useTranslation('rating');
  const fmt = useFormat();
  const navigate = useNavigate();
  const lang = i18n.language.startsWith('el') ? 'el' : 'en';
  const reperform = useReperform();
  const exporter = useExport();
  const [attaching, setAttaching] = useState(false);
  const { header, totals } = sheet;
  const money = (amount: string) => fmt.money({ amount, currency: header.currency });

  const download = (format: 'CSV' | 'JSON') => {
    exporter.mutate(
      { worksheetId: id, format },
      {
        onSuccess: ({ document: d }) => {
          saveText(d.fileName, d.contentType, d.content);
        },
      },
    );
  };

  return (
    <>
      <PageHeader
        overline={t('overline')}
        title={t('worksheet.title')}
        recordId={`${id.slice(0, 12)}…`}
        subtitle={<DataStatusPill dataStatus={header.dataStatus} />}
        facts={[
          {
            id: 'product',
            label: t('detail.product'),
            value: `${header.productCode} ${header.productVersion}`,
          },
          { id: 'basis', label: t('worksheet.basisDate'), value: fmt.date(header.ratingBasisDate) },
          { id: 'mode', label: t('worksheet.mode'), value: header.mode ?? '—' },
          { id: 'gross', label: t('worksheet.gross'), value: money(totals.gross) },
        ]}
        actions={
          <>
            <Button
              variant="primary"
              isLoading={reperform.isPending}
              onPress={() => {
                reperform.mutate(id);
              }}
            >
              {t('worksheet.reperform')}
            </Button>
            <Button
              variant="secondary"
              isLoading={exporter.isPending}
              onPress={() => {
                download('CSV');
              }}
            >
              {t('worksheet.exportCsv')}
            </Button>
            <Button
              variant="secondary"
              isLoading={exporter.isPending}
              onPress={() => {
                download('JSON');
              }}
            >
              {t('worksheet.exportJson')}
            </Button>
            <Button
              variant="secondary"
              onPress={() => {
                setAttaching(true);
              }}
            >
              {t('worksheet.attach')}
            </Button>
          </>
        }
      />
      {header.notice ? (
        <p className={styles.callout} role="note">
          {header.notice}
        </p>
      ) : null}
      {exporter.isError ? (
        <ProblemBanner error={exporter.error} title={t('worksheet.exportFailed')} />
      ) : null}
      {reperform.isError ? (
        <ProblemBanner error={reperform.error} title={t('worksheet.reperformFailed')} />
      ) : null}
      {reperform.data ? (
        <Section title={t('worksheet.reperformResult')} family="info">
          <div className={staff.stack} role="status">
            <div>
              {reperform.data.matchResult.match ? (
                <StatusPill semantic="success" text={t('worksheet.identical')} />
              ) : (
                <StatusPill semantic="error" text={t('worksheet.drift')} />
              )}
            </div>
            <KeyValueList
              aria-label={t('worksheet.reperformResult')}
              items={[
                {
                  id: 'stored',
                  label: t('worksheet.storedHash'),
                  kind: 'mono',
                  value: <Hash value={reperform.data.matchResult.storedHash} />,
                },
                {
                  id: 'again',
                  label: t('worksheet.reperformedHash'),
                  kind: 'mono',
                  value: <Hash value={reperform.data.matchResult.reperformedHash} />,
                },
                {
                  id: 'intact',
                  label: t('worksheet.storedIntact'),
                  value: reperform.data.matchResult.storedIntact ? t('common.yes') : t('common.no'),
                },
                {
                  id: 'drift',
                  label: t('worksheet.driftCount'),
                  value: String(reperform.data.matchResult.drift.length),
                },
              ]}
            />
          </div>
        </Section>
      ) : null}

      <Section title={t('worksheet.breakdown')} family="brand">
        <div className={styles.scroll}>
          <table className={styles.plain} aria-label={t('worksheet.breakdown')}>
            <thead>
              <tr>
                <th scope="col">{t('worksheet.coverage')}</th>
                <th scope="col">{t('worksheet.charge')}</th>
                <th scope="col" className={styles.num}>
                  {t('worksheet.premium')}
                </th>
                <th scope="col" className={styles.num}>
                  {t('worksheet.tax')}
                </th>
              </tr>
            </thead>
            <tbody>
              {sheet.lines.map((line) => {
                const taxes = sheet.taxes.filter((x) => x.coverageCode === line.coverageCode);
                const tax = taxes.reduce((sum, x) => sum + Number(x.amount), 0);
                return (
                  <tr key={`${line.segmentId}-${line.elementId ?? ''}-${line.chargeType}`}>
                    <th scope="row">{line.coverageCode}</th>
                    <td>{line.chargeType}</td>
                    <td className={styles.num}>{money(line.annualPremium)}</td>
                    <td className={styles.num}>{money(tax.toFixed(2))}</td>
                  </tr>
                );
              })}
            </tbody>
            <tfoot>
              <tr>
                <th scope="row" colSpan={2}>
                  {t('worksheet.totals')}
                </th>
                <td className={styles.num}>{money(totals.coveragePremium)}</td>
                <td className={styles.num}>{money(totals.tax)}</td>
              </tr>
              <tr>
                <th scope="row" colSpan={3}>
                  {t('worksheet.gross')}
                </th>
                <td className={styles.num}>
                  <strong>{money(totals.gross)}</strong>
                </td>
              </tr>
            </tfoot>
          </table>
        </div>
      </Section>

      {sheet.lines.map((line) => (
        <Section
          key={`${line.segmentId}-${line.elementId ?? ''}-${line.chargeType}`}
          title={t('worksheet.trace', { coverage: line.coverageCode })}
          family="teal"
          headingLevel={3}
          meta={money(line.annualPremium)}
        >
          <div className={styles.scroll}>
            <table
              className={cx(styles.plain, styles.trace)}
              aria-label={t('worksheet.trace', { coverage: line.coverageCode })}
            >
              <thead>
                <tr>
                  <th scope="col">{t('worksheet.step')}</th>
                  <th scope="col">{t('worksheet.rule')}</th>
                  <th scope="col" className={styles.num}>
                    {t('worksheet.value')}
                  </th>
                  <th scope="col" className={styles.num}>
                    {t('worksheet.before')}
                  </th>
                  <th scope="col" className={styles.num}>
                    {t('worksheet.after')}
                  </th>
                  <th scope="col">{t('worksheet.explanation')}</th>
                </tr>
              </thead>
              <tbody>
                {line.steps.map((step) => (
                  <tr key={step.step} className={styles.step} data-applied={step.applied}>
                    <th scope="row">
                      {step.step}
                      {step.applied ? null : (
                        <span className="ds-caption"> ({t('worksheet.notApplied')})</span>
                      )}
                    </th>
                    <td>{step.rule ?? '—'}</td>
                    <td className={styles.num}>{step.value ?? '—'}</td>
                    <td className={styles.num}>{step.before}</td>
                    <td className={styles.num}>{step.after}</td>
                    <td>{step.explanation?.[lang] ?? step.explanation?.en ?? '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Section>
      ))}

      <Section title={t('worksheet.taxes')} family="warning" count={sheet.taxes.length}>
        <div className={styles.scroll}>
          <table className={styles.plain} aria-label={t('worksheet.taxes')}>
            <thead>
              <tr>
                <th scope="col">{t('worksheet.coverage')}</th>
                <th scope="col">{t('worksheet.charge')}</th>
                <th scope="col" className={styles.num}>
                  {t('worksheet.base')}
                </th>
                <th scope="col" className={styles.num}>
                  {t('worksheet.rate')}
                </th>
                <th scope="col" className={styles.num}>
                  {t('worksheet.amount')}
                </th>
                <th scope="col">{t('worksheet.legal')}</th>
              </tr>
            </thead>
            <tbody>
              {sheet.taxes.map((x) => (
                <tr key={`${x.coverageCode}-${x.chargeType}`}>
                  <th scope="row">{x.coverageCode}</th>
                  <td>{x.chargeType}</td>
                  <td className={styles.num}>{money(x.base)}</td>
                  <td className={styles.num}>{x.rate}</td>
                  <td className={styles.num}>{money(x.amount)}</td>
                  <td>
                    {x.provisional ? t('worksheet.provisional') : (x.legalStatus ?? '—')}
                    {x.legalSourceRef ? (
                      <span className="ds-caption"> · {x.legalSourceRef}</span>
                    ) : null}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </Section>

      <Section title={t('worksheet.pins')} family="plum">
        <KeyValueList
          aria-label={t('worksheet.pins')}
          items={[
            {
              id: 'artefact',
              label: t('worksheet.artefact'),
              value: (
                <Button
                  variant="link"
                  onPress={() => void navigate(`/rating/artefacts/${header.ratingArtefactHash}`)}
                >
                  {header.ratingArtefact ?? header.ratingArtefactHash.slice(0, 12)}
                </Button>
              ),
            },
            {
              id: 'artefactHash',
              label: t('detail.hash'),
              kind: 'mono',
              value: <Hash value={header.ratingArtefactHash} />,
            },
            {
              id: 'config',
              label: t('worksheet.configHash'),
              kind: 'mono',
              value: header.configurationHash ? <Hash value={header.configurationHash} /> : null,
            },
            {
              id: 'input',
              label: t('worksheet.inputHash'),
              kind: 'mono',
              value: header.inputHash ? <Hash value={header.inputHash} /> : null,
            },
            { id: 'engine', label: t('detail.engine'), value: header.engineVersion },
            ...Object.entries(header.tableHashes ?? {}).map(([slot, hash]) => ({
              id: `table-${slot}`,
              label: slot,
              kind: 'mono' as const,
              value: <Hash value={hash} />,
            })),
          ]}
        />
      </Section>

      {attaching ? (
        <AttachDialog
          id={id}
          onClose={() => {
            setAttaching(false);
          }}
        />
      ) : null}
    </>
  );
}

function AttachDialog({ id, onClose }: { id: string; onClose: () => void }) {
  const { t } = useTranslation('rating');
  const attach = useAttach();
  const [transactionRef, setTransactionRef] = useState('');
  const [policyRef, setPolicyRef] = useState('');
  const [touched, setTouched] = useState(false);
  const valid = guid.test(transactionRef.trim());
  const body = {
    worksheetIds: [id],
    transactionRef: transactionRef.trim(),
    ...(policyRef.trim() ? { policyRef: policyRef.trim() } : {}),
  };
  return (
    <CommandDialog
      title={t('attach.title')}
      lead={t('attach.lead')}
      submitLabel={t('attach.submit')}
      doneLabel={t('attach.done')}
      payload={body}
      valid={valid}
      onInvalid={() => {
        setTouched(true);
      }}
      run={(key) => attach.mutateAsync({ body, key })}
      isBusy={attach.isPending}
      error={attach.error}
      onClose={onClose}
    >
      <TextField
        label={t('attach.transaction')}
        value={transactionRef}
        onChange={setTransactionRef}
        spellCheck={false}
        errorMessage={touched && !valid ? t('attach.invalid') : undefined}
      />
      <TextField label={t('attach.policy')} value={policyRef} onChange={setPolicyRef} />
    </CommandDialog>
  );
}
