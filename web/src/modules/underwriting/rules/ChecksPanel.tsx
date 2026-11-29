import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Banner, Button, KpiTile, StatusPill, TextField, announce } from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import {
  runCheck,
  simulateRuleSet,
  type RuleSetSimulateResponse,
  type RuleSetValidationReport,
} from './api';
import local from './rules.module.css';

/** Every finding of a validate or test run at once: compile state, untested rules, test outcomes. */
export function ValidationReport({ report }: { report: RuleSetValidationReport }) {
  const { t } = useTranslation('underwriting');
  return (
    <div className={local.stack}>
      <div className={local.chips}>
        <StatusPill
          semantic={report.valid ? 'success' : 'error'}
          text={report.valid ? t('rules.checks.valid') : t('rules.checks.invalid')}
          announceChanges={false}
        />
        <StatusPill
          semantic={report.compiles ? 'success' : 'error'}
          text={report.compiles ? t('rules.checks.compiles') : t('rules.checks.noCompile')}
          announceChanges={false}
        />
        {report.contentHash ? (
          <span className={local.code} title={t('rules.checks.hash')}>
            {report.contentHash.slice(0, 12)}
          </span>
        ) : null}
      </div>
      {report.issues.length > 0 ? (
        <ul className={local.reportList} aria-label={t('rules.checks.findings')}>
          {report.issues.map((issue, index) => (
            <li
              key={`${issue.code}-${issue.ruleId ?? ''}-${issue.testCase ?? ''}-${String(index)}`}
              className={local.reportItem}
              data-tone="danger"
            >
              <span className={local.code}>
                {issue.code}
                {issue.ruleId ? ` · ${issue.ruleId}` : ''}
                {issue.testCase ? ` · ${issue.testCase}` : ''}
              </span>
              <span>{issue.message}</span>
            </li>
          ))}
        </ul>
      ) : (
        <p className={local.hint}>{t('rules.checks.noFindings')}</p>
      )}
      {report.uncoveredRuleIds.length > 0 ? (
        <Banner variant="warning" title={t('rules.checks.uncovered')} live="none">
          {report.uncoveredRuleIds.join(', ')}
        </Banner>
      ) : null}
      {report.testResults.length > 0 ? (
        <ul className={local.reportList} aria-label={t('rules.checks.testResults')}>
          {report.testResults.map((result) => (
            <li
              key={result.name}
              className={local.reportItem}
              data-tone={result.passed ? 'success' : 'danger'}
            >
              <span>
                <StatusPill
                  semantic={result.passed ? 'success' : 'error'}
                  text={result.passed ? t('rules.checks.passed') : t('rules.checks.failed')}
                  announceChanges={false}
                />{' '}
                <span className={local.code}>{result.name}</span>
              </span>
              <span className={local.hint}>
                {t('rules.checks.matched')}:{' '}
                {(result.matchedRuleIds ?? []).length === 0
                  ? t('rules.testCases.noHit')
                  : (result.matchedRuleIds ?? []).join(', ')}
              </span>
              {result.failure ? <span>{result.failure}</span> : null}
            </li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}

/** Validate and Test: both compile the stored version and report every finding; test also runs the cases. */
export function ChecksPanel(props: {
  code: string;
  version: string;
  initial: RuleSetValidationReport;
}) {
  const { t } = useTranslation('underwriting');
  const [report, setReport] = useState<RuleSetValidationReport | null>(null);
  const mutation = useMutation({
    mutationFn: (kind: 'validate' | 'test') => runCheck(kind, props.code, props.version),
    onSuccess: (result) => {
      setReport(result);
      announce(result.valid ? t('rules.checks.valid') : t('rules.checks.invalid'));
    },
  });
  return (
    <div className={local.stack}>
      <div className={local.toolbarGroup}>
        <Button
          variant="secondary"
          isLoading={mutation.isPending && mutation.variables === 'validate'}
          onPress={() => {
            mutation.mutate('validate');
          }}
        >
          {t('rules.checks.validate')}
        </Button>
        <Button
          variant="secondary"
          isLoading={mutation.isPending && mutation.variables === 'test'}
          onPress={() => {
            mutation.mutate('test');
          }}
        >
          {t('rules.checks.test')}
        </Button>
      </div>
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('rules.checks.runFailed')} />
      ) : null}
      <ValidationReport report={report ?? props.initial} />
    </div>
  );
}

/** Simulate: the version against the stored evaluations of its product and checkpoint, hit changes only, nothing written. */
export function SimulatePanel(props: { code: string; version: string }) {
  const { t } = useTranslation('underwriting');
  const [limit, setLimit] = useState('100');
  const [result, setResult] = useState<RuleSetSimulateResponse | null>(null);
  const size = Number(limit);
  const sizeInvalid = !Number.isInteger(size) || size < 1 || size > 1000;
  const mutation = useMutation({
    mutationFn: () => simulateRuleSet(props.code, props.version, size),
    onSuccess: (response) => {
      setResult(response);
      announce(t('rules.simulate.done', { count: response.changed }));
    },
  });
  return (
    <div className={local.stack}>
      <p className={local.hint}>{t('rules.simulate.lead')}</p>
      <div className={local.filters}>
        <div className={local.filterField}>
          <TextField
            label={t('rules.simulate.limit')}
            inputMode="numeric"
            value={limit}
            onChange={setLimit}
            errorMessage={sizeInvalid ? t('rules.simulate.limitInvalid') : undefined}
          />
        </div>
        <Button
          variant="primary"
          isLoading={mutation.isPending}
          onPress={() => {
            if (!sizeInvalid) mutation.mutate();
          }}
        >
          {t('rules.simulate.run')}
        </Button>
      </div>
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('rules.simulate.failed')} />
      ) : null}
      {result ? (
        <>
          <div className={local.kpis}>
            <KpiTile label={t('rules.simulate.evaluated')} value={result.evaluated} />
            <KpiTile label={t('rules.simulate.changed')} value={result.changed} />
            <KpiTile label={t('rules.simulate.newReferrals')} value={result.newReferrals} />
            <KpiTile label={t('rules.simulate.newDeclines')} value={result.newDeclines} />
          </div>
          {result.warnings.map((warning) => (
            <Banner
              key={warning}
              variant="info"
              title={t(`rules.simulate.warning.${warning}`, { defaultValue: warning })}
              live="none"
            />
          ))}
          {result.items.length === 0 ? (
            <p className={local.hint}>{t('rules.simulate.noChanges')}</p>
          ) : (
            <div
              className={local.scroll}
              role="region"
              aria-label={t('rules.simulate.diff')}
              tabIndex={0}
            >
              <table className={local.grid}>
                <thead>
                  <tr>
                    <th scope="col">{t('rules.simulate.evaluation')}</th>
                    <th scope="col">{t('rules.simulate.outcome')}</th>
                    <th scope="col">{t('rules.simulate.added')}</th>
                    <th scope="col">{t('rules.simulate.removed')}</th>
                  </tr>
                </thead>
                <tbody>
                  {result.items.map((item) => (
                    <tr key={item.evaluationId}>
                      <th scope="row" className={local.code}>
                        {item.evaluationId.slice(0, 8)}
                      </th>
                      <td>
                        {item.recordedOutcome} → {item.simulatedOutcome}
                        {item.error ? ` (${item.error})` : ''}
                      </td>
                      <td className={local.diffAdded}>{item.addedRuleIds.join(', ') || '—'}</td>
                      <td className={local.diffRemoved}>{item.removedRuleIds.join(', ') || '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </>
      ) : null}
    </div>
  );
}
