import { useDevSession } from '../../../dev-auth/devAuth';
import { sameActor, type ComplaintCase } from './api';

/** True when redress above zero was awarded (an unreadable amount counts as awarded: fail closed). */
export function redressAwarded(amount: string | undefined): boolean {
  if (!amount || amount.trim() === '') return false;
  const n = Number(amount);
  return Number.isNaN(n) ? true : n > 0;
}

/** Which commands the case offers: only a reflection of its state, the server enforces the rules. */
export function useCaseAbilities(data: ComplaintCase) {
  const session = useDevSession();
  const c = data.complaint;
  const status = c?.status;
  const replyStatus = (c?.replyStatus ?? 'NONE').toUpperCase();
  const worked = status === 'ACKNOWLEDGED' || status === 'UNDER_INVESTIGATION';
  const ownReply = sameActor(session?.user.actorKey, c?.replyAuthor);
  return {
    /** The signed-in user drafted the pending reply: segregation of duties, the approve control is not offered. */
    ownReply,
    pending: replyStatus === 'PENDING_APPROVAL',
    classify: status !== undefined && status !== 'CLOSED',
    link: status !== undefined && status !== 'CLOSED',
    acknowledge: status === 'RECEIVED',
    addAction: worked,
    submitReply: worked && replyStatus !== 'PENDING_APPROVAL',
    approveReply: replyStatus === 'PENDING_APPROVAL' && !ownReply,
    escalate: status === 'ANSWERED',
    close: status === 'ANSWERED' || status === 'ESCALATED',
  };
}
