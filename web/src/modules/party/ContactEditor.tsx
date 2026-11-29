import { parseDate } from '@internationalized/date';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../api/idempotency';
import type { ContactPointInput, ContactPointView } from '../../api/types';
import { Checkbox, DatePicker, Select, TextField, announce } from '../../design-system';
import { useAddLocation, useUpdateLocation } from './api';
import local from './party.module.css';
import { PartyActionDialog } from './PartyActionDialog';

const contactTypes = ['MOBILE', 'LANDLINE', 'WORK_PHONE', 'FAX', 'EMAIL', 'SECURE_INBOX'] as const;
const purposes = ['PERSONAL', 'WORK'] as const;

/** Add a contact point, or change the current one (the old value stays as history). */
export function ContactEditor({
  partyId,
  recordVersion,
  contact,
  onClose,
}: {
  partyId: string;
  recordVersion: number;
  contact?: ContactPointView;
  onClose: () => void;
}) {
  const { t } = useTranslation('party');
  const { keyFor, release } = useIdempotencyKey();
  const [type, setType] = useState<string | null>(contact?.type ?? 'MOBILE');
  const [value, setValue] = useState(contact?.value ?? '');
  const [purpose, setPurpose] = useState<string | null>(contact?.purpose ?? 'PERSONAL');
  const [primary, setPrimary] = useState(contact?.primary ?? true);
  const [validFrom, setValidFrom] = useState('');
  const [tried, setTried] = useState(false);
  const add = useAddLocation(partyId);
  const update = useUpdateLocation(partyId);
  const mutation = contact ? update : add;

  const trimmed = value.trim();
  const valueError = !trimmed
    ? t('create.errors.required')
    : type === 'EMAIL' && !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(trimmed)
      ? t('create.errors.email')
      : undefined;

  const submit = async () => {
    setTried(true);
    if (!type || !purpose || valueError) return;
    const contactPoint: ContactPointInput = {
      type: type as ContactPointInput['type'],
      value: trimmed,
      purpose: purpose as NonNullable<ContactPointInput['purpose']>,
      primary,
    };
    const common = {
      contactPoint,
      ...(validFrom ? { validFrom } : {}),
      expectedRecordVersion: recordVersion,
    };
    try {
      if (contact) {
        await update.mutateAsync({
          locationId: contact.contactPointId,
          request: common,
          key: keyFor(common),
        });
      } else {
        const request = { partyId, ...common };
        await add.mutateAsync({ request, key: keyFor(request) });
      }
      release();
      announce(t(contact ? 'location.contact.changed' : 'location.contact.added'));
      onClose();
    } catch {
      // Shown in the dialog; the input is kept for the retry.
    }
  };

  return (
    <PartyActionDialog
      title={t(contact ? 'location.contact.changeTitle' : 'location.contact.addTitle')}
      lead={t(contact ? 'location.contact.changeLead' : 'location.contact.addLead')}
      submitLabel={t(contact ? 'location.contact.changeSubmit' : 'location.contact.addSubmit')}
      failedTitle={t('location.contact.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <div className={local.fields}>
        <div>
          <Select
            label={t('location.contact.type')}
            isRequired
            options={contactTypes.map((c) => ({ id: c, label: t(`contactType.${c}`) }))}
            value={type}
            onChange={setType}
          />
        </div>
        <div>
          <Select
            label={t('location.contact.purpose')}
            isRequired
            options={purposes.map((p) => ({ id: p, label: t(`contactPurpose.${p}`) }))}
            value={purpose}
            onChange={setPurpose}
          />
        </div>
        <div className={local.wide}>
          <TextField
            label={t('location.contact.value')}
            isRequired
            autoComplete="off"
            type={type === 'EMAIL' ? 'email' : 'text'}
            value={value}
            onChange={setValue}
            errorMessage={tried ? valueError : undefined}
          />
        </div>
        <div>
          <DatePicker
            label={t('location.effectiveFrom')}
            description={t('location.effectiveFromHelp')}
            value={validFrom ? parseDate(validFrom) : null}
            onChange={(date) => {
              setValidFrom(date ? date.toString() : '');
            }}
          />
        </div>
      </div>
      <Checkbox isSelected={primary} onChange={setPrimary}>
        {t('location.primary')}
      </Checkbox>
    </PartyActionDialog>
  );
}
