import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { Button } from '../../../design-system';
import { readSession } from '../../../dev-auth/devAuth';
import { useStatusModel } from '../lifecycle/api';
import { RescindDialog } from '../lifecycle/LifecycleDialogs';
import { hasAnyRole, isSuspended, lifecycleOffers, lifecycleRoles } from '../lifecycle/model';
import { actionAvailability, hasServicingRole, type ServicingAction } from './model';
import styles from './PolicyFile.module.css';

const actions: {
  id: ServicingAction;
  path: string;
  variant: 'secondary' | 'danger' | 'primary';
}[] = [
  { id: 'change', path: 'change', variant: 'secondary' },
  { id: 'cancel', path: 'cancel', variant: 'secondary' },
  { id: 'renew', path: 'renew', variant: 'primary' },
];

/**
 * Change / Cancel / Renew now. Hidden without the servicing permission; otherwise a button that opens the
 * servicing screen when the term state allows it, or stays focusable with the reason when it does not. The
 * policy id is an opaque id; no personal data goes into the route (PITFALLS 18).
 */
export function ActionBar({
  policyId,
  termState,
  renewalExists,
  transactions,
}: {
  policyId: string;
  termState: string | undefined;
  renewalExists: boolean;
  /** Transactions of the viewed term: the suspension flag is derived from them. */
  transactions?: readonly { kind: string; sequence: number }[] | undefined;
}) {
  const { t } = useTranslation('policy');
  const navigate = useNavigate();
  const roles = readSession()?.user.roles ?? [];
  const permitted = hasServicingRole(roles);
  const model = useStatusModel();
  const [rescindOpen, setRescindOpen] = useState(false);
  const offers = lifecycleOffers({
    permitted: hasAnyRole(roles, lifecycleRoles),
    model: model.data,
    termState,
    suspended: isSuspended(transactions),
  });
  const lifecycle = (
    [
      { id: 'reinstate', on: offers.reinstate, go: 'reinstate' },
      { id: 'suspend', on: offers.suspend, go: 'suspend' },
      { id: 'reactivate', on: offers.reactivate, go: 'suspend' },
    ] as const
  ).filter((x) => x.on);
  const visible = actions
    .map((a) => ({
      ...a,
      availability: actionAvailability(a.id, { permitted, termState, renewalExists }),
    }))
    .filter((a) => a.availability.status !== 'hidden');
  if (visible.length === 0 && lifecycle.length === 0 && !offers.rescind) return null;
  return (
    <div className={styles.actionBar} role="group" aria-label={t('file.actions.label')}>
      {visible.map((a) => (
        <Button
          key={a.id}
          variant={a.variant}
          {...(a.availability.status === 'disabled'
            ? { disabledReason: t(`file.actions.reason.${a.availability.reason}`) }
            : {})}
          onPress={() => {
            void navigate(`/policies/${encodeURIComponent(policyId)}/${a.path}`);
          }}
        >
          {t(`file.actions.${a.id}`)}
        </Button>
      ))}
      {lifecycle.map((a) => (
        <Button
          key={a.id}
          variant="secondary"
          onPress={() => {
            void navigate(`/policies/${encodeURIComponent(policyId)}/${a.go}`);
          }}
        >
          {t(`file.actions.${a.id}`)}
        </Button>
      ))}
      {offers.rescind ? (
        <Button
          variant="secondary"
          onPress={() => {
            setRescindOpen(true);
          }}
        >
          {t('file.actions.rescind')}
        </Button>
      ) : null}
      {rescindOpen ? (
        <RescindDialog
          policyId={policyId}
          onClose={() => {
            setRescindOpen(false);
          }}
        />
      ) : null}
    </div>
  );
}
