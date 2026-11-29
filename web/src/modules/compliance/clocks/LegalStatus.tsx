import { useTranslation } from 'react-i18next';

import { StatusPill } from '../../../design-system';

const semantic = {
  VERIFIED: 'success',
  SECONDARYSOURCE: 'info',
  ILLUSTRATIVE: 'warning',
  UNVERIFIED: 'error',
  PENDINGOPINION: 'warning',
} as const;

const norm = (s: string | undefined) => (s ?? '').toUpperCase().replace(/[\s_-]/g, '');

/** The legal status of a clock value (D-REG-04); an unknown or missing status reads as unverified, never as confirmed. */
export function LegalStatusPill({ status }: { status: string | undefined }) {
  const { t } = useTranslation('compliance');
  const key = norm(status);
  const known = key in semantic;
  return (
    <StatusPill
      semantic={known ? semantic[key as keyof typeof semantic] : 'error'}
      text={t(`clocks.legal.${known ? key : 'UNKNOWN'}`)}
    />
  );
}
