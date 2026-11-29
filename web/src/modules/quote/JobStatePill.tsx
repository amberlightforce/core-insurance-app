import { StatusPill } from '../../design-system';

type JobPillState =
  | 'draft'
  | 'quoted'
  | 'bound'
  | 'withdrawn'
  | 'declined'
  | 'notTaken'
  | 'expired'
  | 'scheduled'
  | 'rescinded';

const states: Record<string, JobPillState | undefined> = {
  DRAFT: 'draft',
  QUOTED: 'quoted',
  BOUND: 'bound',
  WITHDRAWN: 'withdrawn',
  DECLINED: 'declined',
  NOT_TAKEN: 'notTaken',
  EXPIRED: 'expired',
  SCHEDULED: 'scheduled',
  RESCINDED: 'rescinded',
};

/** Quote job state through the single status map. */
export function JobStatePill({ state }: { state: string }) {
  const mapped = states[state];
  return mapped ? (
    <StatusPill entity="job" state={mapped} announceChanges={false} />
  ) : (
    <StatusPill semantic="info" subLabel={state} announceChanges={false} />
  );
}
