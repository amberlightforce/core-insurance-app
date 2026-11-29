import { parseDate, today } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import type { AddressInput, PartyAddressView } from '../../api/types';
import { Checkbox, CheckboxGroup, DatePicker, TextField, announce } from '../../design-system';
import { useAddLocation, useUpdateLocation } from './api';
import local from './party.module.css';
import { PartyActionDialog } from './PartyActionDialog';

const addressTypes = ['LEGAL', 'MAILING', 'RISK', 'GARAGING', 'BILLING', 'BUSINESS'] as const;

interface AddressForm {
  types: string[];
  primary: boolean;
  street: string;
  number: string;
  building: string;
  floor: string;
  unit: string;
  postcode: string;
  locality: string;
  municipality: string;
  validFrom: string;
}

function initial(address: PartyAddressView | undefined): AddressForm {
  const n = address?.native;
  return {
    types: address ? [...address.types] : ['MAILING'],
    primary: address?.primary ?? true,
    street: n?.street ?? '',
    number: n?.number ?? '',
    building: n?.building ?? '',
    floor: n?.floor ?? '',
    unit: n?.unit ?? '',
    postcode: n?.postcode ?? '',
    locality: n?.locality ?? '',
    municipality: n?.municipality ?? '',
    validFrom: '',
  };
}

const opt = (value: string) => (value.trim() === '' ? undefined : value.trim());

/** The AddressInput the form posts (Greek native script; only filled optional parts are sent). */
function toAddressInput(form: AddressForm): AddressInput {
  const optionals = {
    number: opt(form.number),
    building: opt(form.building),
    floor: opt(form.floor),
    unit: opt(form.unit),
    municipality: opt(form.municipality),
  };
  return {
    types: form.types as AddressInput['types'],
    primary: form.primary,
    country: 'GR',
    street: form.street.trim(),
    postcode: form.postcode.trim(),
    locality: form.locality.trim(),
    ...Object.fromEntries(Object.entries(optionals).filter(([, v]) => v !== undefined)),
  };
}

/**
 * Add an address (no `address`), or change the current one (pty.Location.update replaces it from the chosen date and
 * keeps the old values as history). Carries the party's record version; a stale one is explained in place.
 */
export function AddressEditor({
  partyId,
  recordVersion,
  address,
  onClose,
}: {
  partyId: string;
  recordVersion: number;
  address?: PartyAddressView;
  onClose: () => void;
}) {
  const { t } = useTranslation('party');
  const { keyFor, release } = useIdempotencyKey();
  const [form, setForm] = useState<AddressForm>(() => initial(address));
  const [tried, setTried] = useState(false);
  const add = useAddLocation(partyId);
  const update = useUpdateLocation(partyId);
  const mutation = address ? update : add;
  const todayDate = today('Europe/Athens');

  const set = (name: keyof AddressForm) => (value: string) => {
    setForm((f) => ({ ...f, [name]: value }));
  };
  const required = t('create.errors.required');
  const errors = {
    types: form.types.length === 0 ? required : undefined,
    street: form.street.trim() === '' ? required : undefined,
    locality: form.locality.trim() === '' ? required : undefined,
    postcode: /^\d{5}$/.test(form.postcode.trim()) ? undefined : t('create.errors.postcode'),
  };
  const invalid = Object.values(errors).some(Boolean);

  const submit = async () => {
    setTried(true);
    if (invalid) return;
    const common = {
      address: toAddressInput(form),
      ...(form.validFrom ? { validFrom: form.validFrom } : {}),
      expectedRecordVersion: recordVersion,
    };
    try {
      if (address) {
        await update.mutateAsync({
          locationId: address.addressId,
          request: common,
          key: keyFor(common),
        });
      } else {
        const request = { partyId, ...common };
        await add.mutateAsync({ request, key: keyFor(request) });
      }
      release();
      announce(t(address ? 'location.address.changed' : 'location.address.added'));
      onClose();
    } catch {
      // Shown in the dialog; the input is kept for the retry.
    }
  };
  const show = (message: string | undefined) => (tried ? message : undefined);

  return (
    <PartyActionDialog
      title={t(address ? 'location.address.changeTitle' : 'location.address.addTitle')}
      lead={t(address ? 'location.address.changeLead' : 'location.address.addLead')}
      submitLabel={t(address ? 'location.address.changeSubmit' : 'location.address.addSubmit')}
      failedTitle={t('location.address.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <CheckboxGroup
        label={t('location.address.types')}
        isRequired
        orientation="horizontal"
        value={form.types}
        onChange={(types) => {
          setForm((f) => ({ ...f, types }));
        }}
        errorMessage={show(errors.types)}
      >
        {addressTypes.map((type) => (
          <Checkbox key={type} value={type}>
            {t(`addressType.${type}`)}
          </Checkbox>
        ))}
      </CheckboxGroup>
      <div className={local.fields}>
        <div className={local.wide}>
          <TextField
            label={t('create.fields.street')}
            isRequired
            autoComplete="off"
            value={form.street}
            onChange={set('street')}
            errorMessage={show(errors.street)}
          />
        </div>
        <div>
          <TextField
            label={t('create.fields.number')}
            autoComplete="off"
            value={form.number}
            onChange={set('number')}
          />
        </div>
        <div>
          <TextField
            label={t('create.fields.postcode')}
            isRequired
            inputMode="numeric"
            autoComplete="off"
            value={form.postcode}
            onChange={set('postcode')}
            errorMessage={show(errors.postcode)}
          />
        </div>
        <div>
          <TextField
            label={t('create.fields.locality')}
            isRequired
            autoComplete="off"
            value={form.locality}
            onChange={set('locality')}
            errorMessage={show(errors.locality)}
          />
        </div>
        <div>
          <TextField
            label={t('location.address.building')}
            autoComplete="off"
            value={form.building}
            onChange={set('building')}
          />
        </div>
        <div>
          <TextField
            label={t('location.address.floor')}
            autoComplete="off"
            value={form.floor}
            onChange={set('floor')}
          />
        </div>
        <div>
          <TextField
            label={t('location.address.unit')}
            autoComplete="off"
            value={form.unit}
            onChange={set('unit')}
          />
        </div>
        <div>
          <TextField
            label={t('location.address.municipality')}
            autoComplete="off"
            value={form.municipality}
            onChange={set('municipality')}
          />
        </div>
        <div>
          <DatePicker
            label={t('location.effectiveFrom')}
            description={t('location.effectiveFromHelp')}
            minValue={address ? parseDate(address.validFrom) : todayDate.subtract({ years: 1 })}
            value={form.validFrom ? parseDate(form.validFrom) : null}
            onChange={(value) => {
              setForm((f) => ({ ...f, validFrom: value ? value.toString() : '' }));
            }}
          />
        </div>
      </div>
      <Checkbox
        isSelected={form.primary}
        onChange={(primary) => {
          setForm((f) => ({ ...f, primary }));
        }}
      >
        {t('location.primary')}
      </Checkbox>
    </PartyActionDialog>
  );
}
