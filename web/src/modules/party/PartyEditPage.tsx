import { parseDate, today } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';

import { useIdempotencyKey } from '../../api/idempotency';
import type { PartyUpdateRequest, PartyView } from '../../api/types';
import {
  Banner,
  Button,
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
import { PageHeader } from '../staff/PageHeader';
import { ProblemBanner } from '../staff/ProblemBanner';
import { QueryView } from '../staff/QueryView';
import styles from '../staff/staff.module.css';
import local from './party.module.css';
import { isStale, useParty, useUpdateParty } from './api';

const languages = ['el', 'en'] as const;

interface EditForm {
  givenNames: string;
  familyName: string;
  fatherName: string;
  birthDate: string;
  legalName: string;
  tradeName: string;
  language: string;
}

function initial(party: PartyView): EditForm {
  const native = party.names.find((n) => n.form === 'NATIVE') ?? party.names[0];
  return {
    givenNames: native?.givenNames ?? '',
    familyName: native?.familyName ?? '',
    fatherName: native?.fatherName ?? '',
    // P2: the birth date is never prefilled. It is entered only to change it.
    birthDate: '',
    legalName: native?.organisationName ?? '',
    tradeName: '',
    language: party.preferredLanguage,
  };
}

/** The PATCH body: only what changed, so an untouched name or the masked birth date is never resent. */
function toUpdateRequest(
  party: PartyView,
  form: EditForm,
  expectedRecordVersion: number,
): PartyUpdateRequest {
  const before = initial(party);
  const request: PartyUpdateRequest = { expectedRecordVersion };
  if (party.partyType === 'PERSON') {
    const nameChanged =
      form.givenNames.trim() !== before.givenNames || form.familyName.trim() !== before.familyName;
    const fatherChanged = form.fatherName.trim() !== before.fatherName;
    if (nameChanged || fatherChanged || form.birthDate) {
      request.person = {
        ...(nameChanged
          ? { givenNames: form.givenNames.trim(), familyName: form.familyName.trim() }
          : {}),
        ...(fatherChanged ? { fatherName: form.fatherName.trim() } : {}),
        ...(form.birthDate ? { birthDate: form.birthDate } : {}),
      };
    }
  } else if (form.legalName.trim() !== before.legalName) {
    request.organisation = { legalName: form.legalName.trim() };
  }
  if (form.language !== party.preferredLanguage) request.preferredLanguage = form.language;
  return request;
}

function EditForm({ party }: { party: PartyView }) {
  const { t } = useTranslation('party');
  const navigate = useNavigate();
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useUpdateParty(party.partyId);
  const [form, setForm] = useState<EditForm>(() => initial(party));
  const [attempts, setAttempts] = useState(0);
  const todayDate = today('Europe/Athens');
  const isPerson = party.partyType === 'PERSON';

  const required = t('create.errors.required');
  const errors: Record<string, string> = {};
  if (isPerson) {
    if (!form.givenNames.trim()) errors.givenNames = required;
    if (!form.familyName.trim()) errors.familyName = required;
  } else if (!form.legalName.trim()) {
    errors.legalName = required;
  }
  const shown = attempts > 0 ? errors : {};
  const summary: ErrorSummaryItem[] = Object.entries(shown).map(([name, message]) => ({
    fieldId: `edit-${name}`,
    message,
  }));
  const set = (name: keyof EditForm) => (value: string) => {
    setForm((f) => ({ ...f, [name]: value }));
  };

  const submit = () => {
    setAttempts((n) => n + 1);
    if (Object.keys(errors).length > 0) return;
    // The version always comes from the latest loaded party, so a retry after a stale refusal carries the new one.
    const request = toUpdateRequest(party, form, party.recordVersion);
    if (Object.keys(request).length === 1 && !request.preferredLanguage) {
      void navigate(`/parties/${party.partyId}`);
      return;
    }
    mutation.mutate(
      { request, key: keyFor(request) },
      {
        onSuccess: () => {
          release();
          announce(t('edit.saved'));
          void navigate(`/parties/${party.partyId}`);
        },
      },
    );
  };
  const stale = mutation.isError && isStale(mutation.error);

  return (
    <div className={styles.page}>
      <PageHeader
        overline={t('overline')}
        title={t('edit.title')}
        recordId={party.partyNumber}
        subtitle={t('edit.subtitle')}
      />
      <form
        noValidate
        className={styles.stack}
        aria-label={t('edit.title')}
        onSubmit={(event) => {
          event.preventDefault();
          submit();
        }}
      >
        <ErrorSummary errors={summary} focusKey={attempts} />
        {stale ? (
          <Banner variant="warning" live="alert" title={t('edit.stale.title')}>
            {t('edit.stale.body')}
          </Banner>
        ) : mutation.isError ? (
          <ProblemBanner error={mutation.error} title={t('edit.failed')} />
        ) : null}
        <FormSection
          title={t(isPerson ? 'create.sections.person' : 'edit.organisation')}
          {...(isPerson ? { description: t('edit.birthDateHelp') } : {})}
        >
          <FormGrid>
            {isPerson ? (
              <>
                <FormGridItem width="md">
                  <TextField
                    id="edit-givenNames"
                    label={t('create.fields.givenNames')}
                    isRequired
                    autoComplete="off"
                    value={form.givenNames}
                    onChange={set('givenNames')}
                    errorMessage={shown.givenNames}
                  />
                </FormGridItem>
                <FormGridItem width="md">
                  <TextField
                    id="edit-familyName"
                    label={t('create.fields.familyName')}
                    isRequired
                    autoComplete="off"
                    value={form.familyName}
                    onChange={set('familyName')}
                    errorMessage={shown.familyName}
                  />
                </FormGridItem>
                <FormGridItem width="md">
                  <TextField
                    id="edit-fatherName"
                    label={t('create.fields.fatherName')}
                    autoComplete="off"
                    value={form.fatherName}
                    onChange={set('fatherName')}
                  />
                </FormGridItem>
              </>
            ) : (
              <FormGridItem width="lg">
                <TextField
                  id="edit-legalName"
                  label={t('edit.legalName')}
                  isRequired
                  autoComplete="off"
                  value={form.legalName}
                  onChange={set('legalName')}
                  errorMessage={shown.legalName}
                />
              </FormGridItem>
            )}
          </FormGrid>
          <div className={local.fields}>
            {isPerson ? (
              <DatePicker
                label={t('create.fields.birthDate')}
                maxValue={todayDate}
                value={form.birthDate ? parseDate(form.birthDate) : null}
                onChange={(value) => {
                  setForm((f) => ({ ...f, birthDate: value ? value.toString() : '' }));
                }}
              />
            ) : null}
            <Select
              label={t('view.fields.language')}
              options={languages.map((l) => ({ id: l, label: t(`language.${l}`) }))}
              value={form.language}
              onChange={(value) => {
                if (value) setForm((f) => ({ ...f, language: value }));
              }}
            />
          </div>
        </FormSection>
        <div className={styles.actions}>
          <Button type="submit" variant="primary" isLoading={mutation.isPending}>
            {t('edit.save')}
          </Button>
          <Button
            variant="secondary"
            onPress={() => {
              void navigate(`/parties/${party.partyId}`);
            }}
          >
            {t('edit.cancel')}
          </Button>
        </div>
      </form>
    </div>
  );
}

/** Edit name, birth date and language (pty.Party.update). The masked birth date is never shown, only replaced. */
export function PartyEditPage() {
  const { partyId = '' } = useParams();
  const { t } = useTranslation('party');
  const query = useParty(partyId);
  return (
    <QueryView query={query} notFoundMessage={t('view.notFound')}>
      {(data) => <EditForm party={data.party} />}
    </QueryView>
  );
}
