import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import {
  Button,
  Select,
  TextField,
  identifierColumn,
  statusColumn,
  textColumn,
  type DataColumn,
} from '../../design-system';
import { hasAnyRole, ratingMakerRoles } from '../../auth/roles';
import { useDevSession } from '../../dev-auth/devAuth';
import { LinkButton } from '../staff/LinkButton';
import { PageHeader, Section } from '../staff/PageHeader';
import { QueryView } from '../staff/QueryView';
import { SimpleTable } from '../staff/SimpleTable';
import staff from '../staff/staff.module.css';
import { useFormat } from '../staff/useFormat';
import { isHash, lifecycles, useArtefacts, type ArtefactItem } from './api';
import { DataStatusPill, LifecyclePill } from './parts';
import styles from './Rating.module.css';

const ALL = 'ALL';

/** Artefact catalogue (BO-RAT-04): filter by lifecycle and data status; open an artefact or a worksheet by id. */
export function ArtefactListPage() {
  const { t } = useTranslation('rating');
  const fmt = useFormat();
  const navigate = useNavigate();
  const session = useDevSession();
  const [status, setStatus] = useState(ALL);
  const [dataStatus, setDataStatus] = useState(ALL);
  const [worksheet, setWorksheet] = useState('');
  const [touched, setTouched] = useState(false);
  const query = useArtefacts({
    status: status === ALL ? '' : status,
    dataStatus: dataStatus === ALL ? '' : dataStatus,
    productCode: '',
  });
  const canImport = hasAnyRole(session?.user.roles ?? [], ratingMakerRoles);

  const columns = useMemo<DataColumn<ArtefactItem>[]>(
    () => [
      textColumn<ArtefactItem>(
        'artefact',
        t('list.columns.artefact'),
        (a) => `${a.manifest?.artefactCode ?? ''} ${a.manifest?.label ?? ''}`.trim(),
        { size: 230 },
      ),
      textColumn<ArtefactItem>(
        'product',
        t('list.columns.product'),
        (a) => `${a.manifest?.productCode ?? ''} ${a.manifest?.productVersion ?? ''}`.trim(),
        { size: 140 },
      ),
      statusColumn<ArtefactItem>(
        'lifecycle',
        t('list.columns.lifecycle'),
        (a) => a.status?.lifecycle ?? '',
        (a) => <LifecyclePill lifecycle={a.status?.lifecycle ?? ''} />,
        { size: 150 },
      ),
      statusColumn<ArtefactItem>(
        'data',
        t('list.columns.data'),
        (a) => a.manifest?.dataStatus ?? '',
        (a) => <DataStatusPill dataStatus={a.manifest?.dataStatus} />,
        { size: 170 },
      ),
      textColumn<ArtefactItem>(
        'steps',
        t('list.columns.steps'),
        (a) => String(a.manifest?.stepCount ?? '—'),
        { size: 80 },
      ),
      textColumn<ArtefactItem>(
        'from',
        t('list.columns.effectiveFrom'),
        (a) => fmt.date(a.status?.effectiveFrom),
        { size: 130 },
      ),
      identifierColumn<ArtefactItem>(
        'hash',
        t('list.columns.hash'),
        (a) => `${a.manifest?.artefactHash.slice(0, 12) ?? ''}…`,
        { size: 150 },
      ),
    ],
    [t, fmt],
  );

  const lookupInvalid = touched && !isHash(worksheet);
  const open = () => {
    setTouched(true);
    if (isHash(worksheet)) void navigate(`/rating/worksheets/${worksheet.trim()}`);
  };

  return (
    <div className={staff.page}>
      <PageHeader
        variant="landing"
        overline={t('overline')}
        title={t('list.title')}
        description={t('list.lead')}
        actions={
          canImport ? (
            <LinkButton to="/rating/import" variant="primary">
              {t('list.import')}
            </LinkButton>
          ) : null
        }
      />
      <Section
        title={t('list.section')}
        family="brand"
        {...(query.data ? { count: query.data.items.length } : {})}
      >
        <div className={styles.filters}>
          <Select
            label={t('list.filter.status')}
            options={[
              { id: ALL, label: t('list.filter.all') },
              ...lifecycles.map((s) => ({ id: s, label: t(`lifecycle.${s}`) })),
            ]}
            value={status}
            onChange={(v) => {
              if (v) setStatus(v);
            }}
          />
          <Select
            label={t('list.filter.data')}
            options={[
              { id: ALL, label: t('list.filter.all') },
              { id: 'ILLUSTRATIVE_TEST_DATA', label: t('dataStatus.illustrative') },
              { id: 'APPROVED', label: t('dataStatus.approved') },
            ]}
            value={dataStatus}
            onChange={(v) => {
              if (v) setDataStatus(v);
            }}
          />
        </div>
        <QueryView query={query}>
          {(page) => (
            <SimpleTable<ArtefactItem>
              aria-label={t('list.section')}
              columns={columns}
              data={page.items}
              getRowId={(a) => a.manifest?.artefactHash ?? ''}
              getRowLabel={(a) => a.manifest?.artefactCode ?? ''}
              onOpen={(a) => {
                if (a.manifest) void navigate(`/rating/artefacts/${a.manifest.artefactHash}`);
              }}
              emptyState={<p className="ds-caption">{t('list.empty')}</p>}
            />
          )}
        </QueryView>
      </Section>
      <Section title={t('list.worksheet.title')} family="teal">
        <p className="ds-caption">{t('list.worksheet.lead')}</p>
        <div className={styles.lookup}>
          <TextField
            label={t('list.worksheet.label')}
            value={worksheet}
            onChange={setWorksheet}
            onKeyDown={(e) => {
              if (e.key === 'Enter') open();
            }}
            spellCheck={false}
            errorMessage={lookupInvalid ? t('list.worksheet.invalid') : undefined}
          />
          <Button variant="secondary" onPress={open}>
            {t('list.worksheet.open')}
          </Button>
        </div>
      </Section>
    </div>
  );
}
