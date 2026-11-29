import { today } from '@internationalized/date';
import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { useIdempotencyKey } from '../../api/idempotency';
import type { IntermediaryCreateRequest, PartySearchItem } from '../../api/types';
import {
  Banner,
  Button,
  Checkbox,
  DatePicker,
  ErrorSummary,
  FormGrid,
  FormGridItem,
  FormSection,
  Select,
  TextField,
  announce,
  type ErrorSummaryItem,
} from '../../design-system';
import { PartySearchPanel } from '../party/PartySearchPanel';
import { LinkButton } from '../staff/LinkButton';
import { PageHeader } from '../staff/PageHeader';
import { ProblemBanner } from '../staff/ProblemBanner';
import styles from '../staff/staff.module.css';
import { createIntermediary } from './api';
import { intermediaryTypes } from './labels';

interface Values {
  intermediaryType: string | null;
  registerName: string;
  chamber: string;
  registerNumber: string;
  registrationCategory: string;
  registrationDate: string;
  registerStatus: string | null;
  validFrom: string;
  collectPremium: boolean;
  issueCoverNotes: boolean;
  bindWithinAuthority: boolean;
  serviceOnly: boolean;
}

const empty: Values = {
  intermediaryType: null,
  registerName: '',
  chamber: '',
  registerNumber: '',
  registrationCategory: '',
  registrationDate: '',
  registerStatus: 'ACTIVE',
  validFrom: '',
  collectPremium: false,
  issueCoverNotes: false,
  bindWithinAuthority: false,
  serviceOnly: false,
};

const requiredText = [
  'registerName',
  'chamber',
  'registerNumber',
  'registrationCategory',
] as const satisfies readonly (keyof Values)[];

/** Create an intermediary for an existing party (pty.Intermediary.create): register data by manual verification. */
export function IntermediaryCreatePage() {
  const { t } = useTranslation('intermediaries');
  const navigate = useNavigate();
  const { keyFor, release } = useIdempotencyKey();
  const [party, setParty] = useState<PartySearchItem | null>(null);
  const [values, setValues] = useState<Values>(empty);
  const [attempts, setAttempts] = useState(0);
  const todayIso = today('Europe/Athens').toString();
  const set = <K extends keyof Values>(key: K, value: Values[K]) => {
    setValues((current) => ({ ...current, [key]: value }));
  };

  const errors: Record<string, string> = {};
  if (attempts > 0) {
    if (!party) errors.party = t('create.errors.party');
    if (!values.intermediaryType) errors.intermediaryType = t('create.errors.required');
    for (const key of requiredText) {
      if (values[key].trim() === '') errors[key] = t('create.errors.required');
    }
    if (!values.registrationDate) errors.registrationDate = t('create.errors.required');
    if (!values.registerStatus) errors.registerStatus = t('create.errors.required');
    if (!values.validFrom) errors.validFrom = t('create.errors.required');
    if (values.registerNumber.trim() !== '' && !/^[A-Za-z0-9\-/. ]+$/.test(values.registerNumber)) {
      errors.registerNumber = t('create.errors.registerNumber');
    }
  }
  const summary: ErrorSummaryItem[] = Object.entries(errors).map(([name, message]) => ({
    fieldId: `intermediary-${name}`,
    message,
  }));

  const mutation = useMutation({
    mutationFn: (request: IntermediaryCreateRequest) =>
      createIntermediary(request, keyFor(request)),
    onSuccess: (response) => {
      release();
      announce(t('create.created', { code: response.intermediary.producerCode }));
      void navigate(`/intermediaries/${response.intermediary.intermediaryId}`);
    },
  });

  const submit = () => {
    setAttempts((n) => n + 1);
    if (
      !party ||
      !values.intermediaryType ||
      !values.registerStatus ||
      !values.registrationDate ||
      !values.validFrom ||
      requiredText.some((key) => values[key].trim() === '') ||
      !/^[A-Za-z0-9\-/. ]+$/.test(values.registerNumber)
    ) {
      return;
    }
    mutation.mutate({
      partyId: party.partyId,
      intermediaryType: values.intermediaryType,
      register: {
        registerName: values.registerName.trim(),
        chamber: values.chamber.trim(),
        registerNumber: values.registerNumber.trim(),
        registrationCategory: values.registrationCategory.trim().toUpperCase(),
        registrationDate: values.registrationDate,
        registerStatus: values.registerStatus as 'ACTIVE' | 'SUSPENDED' | 'DELETED',
      },
      authorities: {
        collectPremium: values.collectPremium,
        issueCoverNotes: values.issueCoverNotes,
        bindWithinAuthority: values.bindWithinAuthority,
        serviceOnly: values.serviceOnly,
      },
      validFrom: values.validFrom,
    });
  };

  const text = (name: (typeof requiredText)[number], label: string) => (
    <FormGridItem>
      <TextField
        id={`intermediary-${name}`}
        label={label}
        isRequired
        value={values[name]}
        onChange={(value) => {
          set(name, value);
        }}
        {...(errors[name] ? { errorMessage: errors[name] } : {})}
      />
    </FormGridItem>
  );

  return (
    <div className={styles.page}>
      <PageHeader overline={t('overline')} title={t('create.title')} />
      <div className={styles.stack}>
        {summary.length > 0 ? <ErrorSummary errors={summary} focusKey={attempts} /> : null}
        <FormSection title={t('create.sections.party')}>
          {party ? (
            <Banner variant="info" title={party.displayName}>
              {party.partyNumber}{' '}
              <Button
                variant="ghost"
                onPress={() => {
                  setParty(null);
                }}
              >
                {t('create.changeParty')}
              </Button>
            </Banner>
          ) : (
            <div id="intermediary-party">
              <PartySearchPanel
                pickOnClick
                label={t('create.partySearch')}
                onOpen={(item) => {
                  setParty(item);
                }}
              />
              {errors.party ? (
                <p role="alert" className={styles.unbalanced}>
                  {errors.party}
                </p>
              ) : null}
            </div>
          )}
        </FormSection>
        <FormSection title={t('create.sections.register')} description={t('create.registerHelp')}>
          <FormGrid>
            <FormGridItem>
              <Select
                id="intermediary-intermediaryType"
                label={t('view.fields.type')}
                isRequired
                options={intermediaryTypes.map((code) => ({ id: code, label: t(`type.${code}`) }))}
                value={values.intermediaryType}
                onChange={(value) => {
                  set('intermediaryType', value);
                }}
                errorMessage={errors.intermediaryType}
              />
            </FormGridItem>
            {text('registerName', t('create.fields.registerName'))}
            {text('chamber', t('create.fields.chamber'))}
            {text('registerNumber', t('view.fields.registerNumber'))}
            {text('registrationCategory', t('create.fields.registrationCategory'))}
            <FormGridItem>
              <DatePicker
                label={t('create.fields.registrationDate')}
                isRequired
                maxValue={today('Europe/Athens')}
                onChange={(date) => {
                  set('registrationDate', date ? date.toString() : '');
                }}
                {...(errors.registrationDate ? { errorMessage: errors.registrationDate } : {})}
              />
            </FormGridItem>
            <FormGridItem>
              <Select
                id="intermediary-registerStatus"
                label={t('view.fields.registerStatus')}
                isRequired
                options={(['ACTIVE', 'SUSPENDED', 'DELETED'] as const).map((s) => ({
                  id: s,
                  label: t(`register.${s}`),
                }))}
                value={values.registerStatus}
                onChange={(value) => {
                  set('registerStatus', value);
                }}
                errorMessage={errors.registerStatus}
              />
            </FormGridItem>
          </FormGrid>
        </FormSection>
        <FormSection title={t('create.sections.code')}>
          <FormGrid>
            <FormGridItem>
              <DatePicker
                label={t('create.fields.codeValidFrom')}
                description={t('create.fields.codeValidFromHelp', { today: todayIso })}
                isRequired
                onChange={(date) => {
                  set('validFrom', date ? date.toString() : '');
                }}
                {...(errors.validFrom ? { errorMessage: errors.validFrom } : {})}
              />
            </FormGridItem>
          </FormGrid>
          <div className={styles.stack}>
            {(
              ['collectPremium', 'issueCoverNotes', 'bindWithinAuthority', 'serviceOnly'] as const
            ).map((key) => (
              <Checkbox
                key={key}
                isSelected={values[key]}
                onChange={(selected) => {
                  set(key, selected);
                }}
              >
                {t(`authority.${key}`)}
              </Checkbox>
            ))}
          </div>
        </FormSection>
        {mutation.isError ? (
          <ProblemBanner error={mutation.error} title={t('create.failed')} />
        ) : null}
        <div className={styles.actions}>
          <Button variant="primary" isLoading={mutation.isPending} onPress={submit}>
            {t('create.submit')}
          </Button>
          <LinkButton to="/intermediaries" variant="secondary">
            {t('create.cancel')}
          </LinkButton>
        </div>
      </div>
    </div>
  );
}
