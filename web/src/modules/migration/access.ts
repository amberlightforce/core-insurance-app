import { dataStewardRoles, migrationRoles, migrationSignoffRoles } from '../../auth/roles';
import { useDevSession } from '../../dev-auth/devAuth';

/**
 * What the signed-in user may do in the migration screens. Buttons only reflect the grants (permissions
 * mig.Wave.plan/convert/adjust/close and mig.Mapping.create/publish need the migration manager, mig.Dq.waive the
 * data steward); the server decides every call.
 */
export function useMigrationCaller() {
  const roles = useDevSession()?.user.roles ?? [];
  const has = (list: readonly string[]) => roles.some((r) => list.includes(r));
  return {
    canWork: has(migrationRoles),
    canWaive: has(dataStewardRoles),
    canSign: has(migrationSignoffRoles),
  };
}
