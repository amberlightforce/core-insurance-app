import { complianceRoles, hasAnyRole } from '../../../auth/roles';
import { readSession } from '../../../dev-auth/devAuth';

/** Compliance officers and the platform admin work the case queue (permissions pty.Screening.caseGet / caseDecide). */
export const screeningRoles = complianceRoles;

export function canWorkScreening(): boolean {
  return hasAnyRole(readSession()?.user.roles ?? [], screeningRoles);
}

/**
 * Whether the signed-in user made this proposal. The server reports the actor key (`USER:dev:compliance`), the
 * session knows the picker id and the key; both spellings are compared. This only hides controls: the server enforces
 * separation of duties (PLT-ERR-SELF-APPROVAL).
 */
export function isOwnProposal(proposedBy: string | null | undefined): boolean {
  const user = readSession()?.user;
  if (!user || !proposedBy) return false;
  const ids = [user.id];
  if (user.actorKey) ids.push(user.actorKey, user.actorKey.replace(/^USER:/, ''));
  return ids.includes(proposedBy) || ids.includes(proposedBy.replace(/^USER:/, ''));
}
