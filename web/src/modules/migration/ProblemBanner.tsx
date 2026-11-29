import { useTranslation } from 'react-i18next';

import { Banner } from '../../design-system';
import { problemOf } from '../staff/problem';

/** A failed command: the server's own explanation (the MIG error code, the Problem detail) with the trace id. */
export function ProblemBanner({ error }: { error: unknown }) {
  const { t } = useTranslation('migration');
  const problem = problemOf(error);
  // A bare 403 is a role problem; a 403 with a MIG rule code (separation of duties) carries its own explanation.
  const rule = problem.status === 403 && (problem.code?.startsWith('MIG-ERR-') ?? false);
  const message =
    problem.status === 403 && !rule
      ? t('errors.forbidden')
      : (problem.detail ?? problem.title ?? t('errors.generic'));
  return (
    <Banner variant="danger" live="alert" title={t('errors.title')}>
      <p>{message}</p>
      {problem.code || problem.traceId ? (
        <p className="ds-caption">
          {problem.code ? <span className="ds-mono">{problem.code}</span> : null}
          {problem.code && problem.traceId ? ' · ' : null}
          {problem.traceId ? t('errors.trace', { id: problem.traceId }) : null}
        </p>
      ) : null}
    </Banner>
  );
}
