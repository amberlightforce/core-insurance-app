import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';

import { Select } from '../../design-system';
import { LinkButton } from '../staff/LinkButton';
import { PageHeader } from '../staff/PageHeader';
import styles from '../staff/staff.module.css';
import { useFormat } from '../staff/useFormat';
import { useRunDetail, useRunHistory } from './martApi';
import { RunDetail } from './RunDetail';

/** /reports/:martId: one mart run in full: figures, as-of picker, compare, lineage, adjust, sign-off and export. */
export function MartPage() {
  const { t } = useTranslation('reports');
  const fmt = useFormat();
  const navigate = useNavigate();
  const { martId = '' } = useParams();
  const history = useRunHistory();
  const detail = useRunDetail(martId);
  const run = detail.data?.run;
  const sameMart = history.runs.filter((r) => run?.mart === r.mart);
  return (
    <div className={styles.page}>
      <PageHeader
        title={
          run ? t(`catalogue.marts.${run.mart}.name`, { defaultValue: run.mart }) : t('page.title')
        }
        overline={t('page.overline')}
        recordId={martId}
        actions={<LinkButton to="/reports">{t('page.back')}</LinkButton>}
      >
        {sameMart.length > 1 ? (
          <Select
            label={t('page.asOf')}
            options={sameMart.map((r) => ({
              id: r.runId,
              label: `${fmt.dateTime(r.createdAt)} · ${r.period || t('run.allPeriods')}`,
            }))}
            value={martId}
            onChange={(id) => {
              if (id) void navigate(`/reports/${id}`);
            }}
          />
        ) : null}
      </PageHeader>
      <RunDetail runId={martId} history={history.runs} page />
    </div>
  );
}
