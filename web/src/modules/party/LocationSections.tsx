import { Pencil, Plus, X } from 'lucide-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import type { ContactPointView, PartyAddressView } from '../../api/types';
import { Button } from '../../design-system';
import { Section } from '../staff/PageHeader';
import styles from '../staff/staff.module.css';
import { AddressEditor } from './AddressEditor';
import { ContactEditor } from './ContactEditor';
import { EndLocationDialog } from './EndLocationDialog';
import local from './party.module.css';

type DialogState =
  | { kind: 'address'; address?: PartyAddressView }
  | { kind: 'contact'; contact?: ContactPointView }
  | { kind: 'end'; locationId: string; label: string }
  | null;

function RowActions({
  label,
  onChange,
  onEnd,
}: {
  label: string;
  onChange: () => void;
  onEnd: () => void;
}) {
  const { t } = useTranslation('party');
  return (
    <div className={local.itemActions}>
      <Button
        variant="ghost"
        size="sm"
        icon={Pencil}
        aria-label={t('location.changeLabel', { label })}
        onPress={onChange}
      >
        {t('location.change')}
      </Button>
      <Button
        variant="danger-ghost"
        size="sm"
        icon={X}
        aria-label={t('location.endLabel', { label })}
        onPress={onEnd}
      >
        {t('location.end.action')}
      </Button>
    </div>
  );
}

/**
 * Addresses and contact points with add, change and end actions (pty.Location.*). Each action opens a dialog that
 * carries the party's current record version. Identifiers and birth date (P2) never pass through this component.
 */
export function LocationSections({
  partyId,
  recordVersion,
  addresses,
  contactPoints,
}: {
  partyId: string;
  recordVersion: number;
  addresses: PartyAddressView[];
  contactPoints: ContactPointView[];
}) {
  const { t } = useTranslation('party');
  const [dialog, setDialog] = useState<DialogState>(null);
  const close = () => {
    setDialog(null);
  };

  return (
    <>
      <Section
        title={t('view.sections.addresses')}
        actions={
          <Button
            variant="secondary"
            size="sm"
            icon={Plus}
            onPress={() => {
              setDialog({ kind: 'address' });
            }}
          >
            {t('location.address.add')}
          </Button>
        }
      >
        {addresses.length > 0 ? (
          <ul className={local.list} aria-label={t('view.sections.addresses')}>
            {addresses.map((a) => {
              const label = a.formattedLines.join(', ');
              return (
                <li key={a.addressId} className={local.item}>
                  <div className={local.itemText}>
                    <span className={local.itemLabel}>
                      {a.types.map((type) => t(`addressType.${type}`)).join(' · ')}
                      {a.primary ? ` · ${t('location.primaryBadge')}` : ''}
                    </span>
                    <span>{label}</span>
                  </div>
                  <RowActions
                    label={label}
                    onChange={() => {
                      setDialog({ kind: 'address', address: a });
                    }}
                    onEnd={() => {
                      setDialog({ kind: 'end', locationId: a.addressId, label });
                    }}
                  />
                </li>
              );
            })}
          </ul>
        ) : (
          <p className={styles.muted}>{t('view.noAddresses')}</p>
        )}
      </Section>
      <Section
        title={t('view.sections.contacts')}
        actions={
          <Button
            variant="secondary"
            size="sm"
            icon={Plus}
            onPress={() => {
              setDialog({ kind: 'contact' });
            }}
          >
            {t('location.contact.add')}
          </Button>
        }
      >
        {contactPoints.length > 0 ? (
          <ul className={local.list} aria-label={t('view.sections.contacts')}>
            {contactPoints.map((c) => (
              <li key={c.contactPointId} className={local.item}>
                <div className={local.itemText}>
                  <span className={local.itemLabel}>
                    {t(`contactType.${c.type}`)}
                    {c.primary ? ` · ${t('location.primaryBadge')}` : ''}
                  </span>
                  <span className="ds-mono">{c.value}</span>
                </div>
                <RowActions
                  label={c.value}
                  onChange={() => {
                    setDialog({ kind: 'contact', contact: c });
                  }}
                  onEnd={() => {
                    setDialog({ kind: 'end', locationId: c.contactPointId, label: c.value });
                  }}
                />
              </li>
            ))}
          </ul>
        ) : (
          <p className={styles.muted}>{t('view.noContacts')}</p>
        )}
      </Section>
      {dialog?.kind === 'address' ? (
        <AddressEditor
          partyId={partyId}
          recordVersion={recordVersion}
          {...(dialog.address ? { address: dialog.address } : {})}
          onClose={close}
        />
      ) : null}
      {dialog?.kind === 'contact' ? (
        <ContactEditor
          partyId={partyId}
          recordVersion={recordVersion}
          {...(dialog.contact ? { contact: dialog.contact } : {})}
          onClose={close}
        />
      ) : null}
      {dialog?.kind === 'end' ? (
        <EndLocationDialog
          partyId={partyId}
          recordVersion={recordVersion}
          locationId={dialog.locationId}
          label={dialog.label}
          onClose={close}
        />
      ) : null}
    </>
  );
}
