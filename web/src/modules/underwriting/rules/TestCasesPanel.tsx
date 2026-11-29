import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Button, EmptyState, TextField } from '../../../design-system';
import { UwActionDialog } from '../workbench/UwActionDialog';
import type { RuleSetDefinition, RuleSetTestCase } from './api';
import local from './rules.module.css';

const list = (text: string) =>
  text
    .split(',')
    .map((part) => part.trim())
    .filter((part) => part !== '');

export interface AddTestCaseDialogProps {
  isBusy: boolean;
  error: unknown;
  onAdd: (testCase: RuleSetTestCase) => void;
  onClose: () => void;
}

/** A test case: a risk and the rule ids that must hit (REQ-UW-038, -040). */
export function AddTestCaseDialog(props: AddTestCaseDialogProps) {
  const { t } = useTranslation('underwriting');
  const [name, setName] = useState('');
  const [year, setYear] = useState('2020');
  const [value, setValue] = useState('15000.00');
  const [cc, setCc] = useState('1400');
  const [usage, setUsage] = useState('PRIVATE');
  const [birth, setBirth] = useState('1985-06-15');
  const [claims, setClaims] = useState('0');
  const [effective, setEffective] = useState('');
  const [expected, setExpected] = useState('');
  const [tried, setTried] = useState(false);
  const bad = {
    name: name.trim() === '',
    year: !/^\d{4}$/.test(year.trim()),
    value: !/^\d+(\.\d{1,2})?$/.test(value.trim()),
    cc: !/^\d+$/.test(cc.trim()),
    claims: !/^\d+$/.test(claims.trim()),
    effective: !/^\d{4}-\d{2}-\d{2}$/.test(effective.trim()),
    birth: list(birth).some((d) => !/^\d{4}-\d{2}-\d{2}$/.test(d)),
  };
  const submit = () => {
    setTried(true);
    if (Object.values(bad).some(Boolean)) return;
    props.onAdd({
      name: name.trim(),
      firstRegistrationYear: year.trim(),
      vehicleValue: value.trim(),
      engineCc: Number(cc),
      usage: usage.trim(),
      driverBirthDates: list(birth),
      claimsLast5Years: Number(claims),
      effectiveDate: effective.trim(),
      expectedRuleIds: list(expected),
    });
  };
  const err = (flag: boolean, key: string) => (tried && flag ? t(key) : undefined);
  return (
    <UwActionDialog
      title={t('rules.testCases.addTitle')}
      lead={t('rules.testCases.addLead')}
      submitLabel={t('rules.testCases.addSubmit')}
      failedTitle={t('rules.testCases.addFailed')}
      isBusy={props.isBusy}
      error={props.error}
      onSubmit={submit}
      onClose={props.onClose}
    >
      <TextField
        label={t('rules.testCases.name')}
        isRequired
        autoFocus
        value={name}
        onChange={setName}
        errorMessage={err(bad.name, 'rules.testCases.required')}
      />
      <div className={local.formGrid}>
        <TextField
          label={t('rules.testCases.year')}
          value={year}
          onChange={setYear}
          errorMessage={err(bad.year, 'rules.testCases.year4')}
        />
        <TextField
          label={t('rules.testCases.value')}
          value={value}
          onChange={setValue}
          errorMessage={err(bad.value, 'rules.testCases.amount')}
        />
        <TextField
          label={t('rules.testCases.cc')}
          value={cc}
          onChange={setCc}
          errorMessage={err(bad.cc, 'rules.testCases.integer')}
        />
        <TextField label={t('rules.testCases.usage')} value={usage} onChange={setUsage} />
        <TextField
          label={t('rules.testCases.claims')}
          value={claims}
          onChange={setClaims}
          errorMessage={err(bad.claims, 'rules.testCases.integer')}
        />
        <TextField
          label={t('rules.testCases.effective')}
          placeholder="2026-11-01"
          value={effective}
          onChange={setEffective}
          errorMessage={err(bad.effective, 'rules.testCases.date')}
        />
      </div>
      <TextField
        label={t('rules.testCases.birth')}
        helperText={t('rules.testCases.listHelp')}
        value={birth}
        onChange={setBirth}
        errorMessage={err(bad.birth, 'rules.testCases.date')}
      />
      <TextField
        label={t('rules.testCases.expected')}
        helperText={t('rules.testCases.expectedHelp')}
        value={expected}
        onChange={setExpected}
      />
    </UwActionDialog>
  );
}

/** The test cases of the version, each with the rules it must hit. */
export function TestCasesPanel(props: {
  definition: RuleSetDefinition;
  editable: boolean;
  onRemove: (name: string) => void;
}) {
  const { t } = useTranslation('underwriting');
  const cases = props.definition.testCases;
  if (cases.length === 0) {
    return (
      <EmptyState
        kind="first-use"
        headingLevel={3}
        headline={t('rules.testCases.emptyTitle')}
        description={t('rules.testCases.emptyBody')}
      />
    );
  }
  return (
    <div
      className={local.scroll}
      role="region"
      aria-label={t('rules.testCases.label')}
      tabIndex={0}
    >
      <table className={local.grid}>
        <thead>
          <tr>
            <th scope="col">{t('rules.testCases.name')}</th>
            <th scope="col">{t('rules.testCases.risk')}</th>
            <th scope="col">{t('rules.testCases.effective')}</th>
            <th scope="col">{t('rules.testCases.expected')}</th>
            {props.editable ? <th scope="col" /> : null}
          </tr>
        </thead>
        <tbody>
          {cases.map((c) => (
            <tr key={c.name}>
              <th scope="row" className={local.ruleId}>
                {c.name}
              </th>
              <td>
                {t('rules.testCases.riskValue', {
                  year: c.firstRegistrationYear,
                  value: c.vehicleValue,
                  cc: c.engineCc,
                  usage: c.usage,
                  claims: c.claimsLast5Years,
                })}
              </td>
              <td>{c.effectiveDate}</td>
              <td className={local.code}>
                {c.expectedRuleIds.length === 0
                  ? t('rules.testCases.noHit')
                  : c.expectedRuleIds.join(', ')}
              </td>
              {props.editable ? (
                <td>
                  <Button
                    variant="danger-ghost"
                    size="sm"
                    aria-label={t('rules.testCases.remove', { name: c.name })}
                    onPress={() => {
                      props.onRemove(c.name);
                    }}
                  >
                    {t('rules.table.removeShort')}
                  </Button>
                </td>
              ) : null}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
