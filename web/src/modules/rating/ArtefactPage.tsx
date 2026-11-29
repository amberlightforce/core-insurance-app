import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { Button, KeyValueList, TextField } from '../../design-system';
import {
  hasAnyRole,
  ratingCheckerRoles,
  ratingMakerRoles,
  ratingRollbackRoles,
} from '../../auth/roles';
import { useDevSession } from '../../dev-auth/devAuth';
import { PageHeader, Section } from '../staff/PageHeader';
import { ProblemBanner } from '../staff/ProblemBanner';
import { QueryView } from '../staff/QueryView';
import staff from '../staff/staff.module.css';
import { useFormat } from '../staff/useFormat';
import {
  useArtefact,
  useArtefactCommand,
  useGoldenRun,
  useRequestRebaseline,
  type ArtefactCommand,
  type ArtefactItem,
} from './api';
import { CommandDialog, DataStatusPill, Hash, LifecyclePill } from './parts';
import styles from './Rating.module.css';

const isDate = (v: string) => /^\d{4}-\d{2}-\d{2}$/.test(v);

/** Artefact detail (BO-RAT-04/06/07): manifest, pinned tables, activation timeline, release actions, golden suites. */
export function ArtefactPage() {
  const { hash = '' } = useParams();
  const { t } = useTranslation('rating');
  const query = useArtefact(hash);
  return (
    <div className={staff.page}>
      <QueryView query={query} notFoundMessage={t('detail.notFound')}>
        {(item) => <Artefact item={item} />}
      </QueryView>
      <p className="ds-caption">{t('detail.stepsNote')}</p>
    </div>
  );
}

function Artefact({ item }: { item: ArtefactItem }) {
  const { t } = useTranslation('rating');
  const fmt = useFormat();
  const session = useDevSession();
  const roles = session?.user.roles ?? [];
  const [dialog, setDialog] = useState<ArtefactCommand | null>(null);
  const manifest = item.manifest;
  const status = item.status;
  if (!manifest || !status) return null;
  const lifecycle = status.lifecycle;
  const maker = hasAnyRole(roles, ratingMakerRoles);
  const checker = hasAnyRole(roles, ratingCheckerRoles);
  const rollbacker = hasAnyRole(roles, ratingRollbackRoles);

  const actions = (
    <>
      {lifecycle === 'DRAFT' && maker ? (
        <Button
          variant="primary"
          onPress={() => {
            setDialog('submit');
          }}
        >
          {t('actions.submit.label')}
        </Button>
      ) : null}
      {(lifecycle === 'SUBMITTED' || lifecycle === 'APPROVED') && checker ? (
        <Button
          variant="primary"
          onPress={() => {
            setDialog('schedule');
          }}
        >
          {t('actions.schedule.label')}
        </Button>
      ) : null}
      {lifecycle === 'SUBMITTED' && checker ? (
        <Button
          variant="secondary"
          onPress={() => {
            setDialog('return');
          }}
        >
          {t('actions.return.label')}
        </Button>
      ) : null}
      {lifecycle === 'SCHEDULED' && rollbacker ? (
        <Button
          variant="secondary"
          onPress={() => {
            setDialog('cancel-schedule');
          }}
        >
          {t('actions.cancelSchedule.label')}
        </Button>
      ) : null}
      {lifecycle === 'ACTIVE' && rollbacker ? (
        <Button
          variant="danger-ghost"
          onPress={() => {
            setDialog('rollback');
          }}
        >
          {t('actions.rollback.label')}
        </Button>
      ) : null}
    </>
  );

  return (
    <>
      <PageHeader
        overline={t('overline')}
        title={`${manifest.artefactCode} ${manifest.label}`}
        recordId={`${manifest.artefactHash.slice(0, 12)}…`}
        subtitle={
          <>
            <LifecyclePill lifecycle={lifecycle} />
            <DataStatusPill dataStatus={manifest.dataStatus} />
          </>
        }
        facts={[
          {
            id: 'product',
            label: t('detail.product'),
            value: `${manifest.productCode} ${manifest.productVersion}`,
          },
          { id: 'steps', label: t('detail.steps'), value: String(manifest.stepCount) },
          { id: 'engine', label: t('detail.engine'), value: manifest.engineVersion },
          { id: 'created', label: t('detail.created'), value: fmt.date(manifest.createdAt) },
        ]}
        actions={actions}
      />
      {manifest.dataStatus === 'ILLUSTRATIVE_TEST_DATA' ? (
        <p className={styles.callout} role="note">
          {t('detail.illustrativeNote')}
        </p>
      ) : null}

      <Section title={t('detail.identity')} family="brand">
        <KeyValueList
          aria-label={t('detail.identity')}
          items={[
            {
              id: 'hash',
              label: t('detail.hash'),
              kind: 'mono',
              value: <Hash value={manifest.artefactHash} />,
            },
            { id: 'code', label: t('detail.code'), value: manifest.artefactCode },
            {
              id: 'from',
              label: t('detail.effectiveFrom'),
              value: fmt.date(status.effectiveFrom),
            },
            { id: 'to', label: t('detail.effectiveTo'), value: fmt.date(status.effectiveTo) },
          ]}
        />
      </Section>

      <Section title={t('detail.tables')} family="teal" count={manifest.tables.length}>
        <div className={styles.scroll}>
          <table className={styles.plain} aria-label={t('detail.tables')}>
            <thead>
              <tr>
                <th scope="col">{t('detail.slot')}</th>
                <th scope="col">{t('detail.tableHash')}</th>
              </tr>
            </thead>
            <tbody>
              {manifest.tables.map((table) => (
                <tr key={table.slot}>
                  <th scope="row">{table.slot}</th>
                  <td>
                    <Hash value={table.hash} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </Section>

      <Section title={t('detail.activations')} family="success" count={status.activations.length}>
        {status.activations.length === 0 ? (
          <p className="ds-caption">{t('detail.noActivations')}</p>
        ) : (
          <ol className={styles.timeline} aria-label={t('detail.activations')}>
            {[...status.activations]
              .sort((a, b) => b.effectiveFrom.localeCompare(a.effectiveFrom))
              .map((a) => (
                <li key={a.activationId} data-active={a.status === 'Active'}>
                  <strong>{a.status}</strong>
                  <span>
                    {t('detail.activationRange', {
                      from: fmt.date(a.effectiveFrom),
                      to: a.effectiveTo ? fmt.date(a.effectiveTo) : t('detail.openEnded'),
                    })}
                  </span>
                  <span className="ds-caption">
                    {t('detail.productVersion', { version: a.productVersion })}
                  </span>
                </li>
              ))}
          </ol>
        )}
      </Section>

      {item.compatibilityRecords && item.compatibilityRecords.length > 0 ? (
        <Section title={t('detail.compatibility')} family="info">
          <div className={styles.scroll}>
            <table className={styles.plain} aria-label={t('detail.compatibility')}>
              <thead>
                <tr>
                  <th scope="col">{t('detail.product')}</th>
                  <th scope="col">{t('detail.relation')}</th>
                  <th scope="col">{t('detail.compatible')}</th>
                </tr>
              </thead>
              <tbody>
                {item.compatibilityRecords.map((c) => (
                  <tr key={`${c.productCode}-${c.productVersion}`}>
                    <td>{`${c.productCode} ${c.productVersion}`}</td>
                    <td>{c.relation}</td>
                    <td>{c.compatible ? t('common.yes') : (c.reason ?? t('common.no'))}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Section>
      ) : null}

      <GoldenSuites hash={manifest.artefactHash} canRebaseline={maker} />

      {dialog ? (
        <ReleaseDialog
          name={dialog}
          item={item}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
    </>
  );
}

function GoldenSuites({ hash, canRebaseline }: { hash: string; canRebaseline: boolean }) {
  const { t } = useTranslation('rating');
  const run = useGoldenRun();
  const [reason, setReason] = useState('');
  const [asking, setAsking] = useState(false);
  const rebaseline = useRequestRebaseline();
  const result = run.data;
  return (
    <Section
      title={t('golden.title')}
      family="plum"
      actions={
        <Button
          variant="secondary"
          isLoading={run.isPending}
          onPress={() => {
            run.mutate(hash);
          }}
        >
          {t('golden.run')}
        </Button>
      }
    >
      <p className="ds-caption">{t('golden.lead')}</p>
      {run.isError ? <ProblemBanner error={run.error} title={t('golden.failed')} /> : null}
      {result ? (
        <>
          <p role="status">
            <strong>
              {result.outcome === 'PASSED' ? t('golden.passed') : t('golden.notPassed')}
            </strong>
          </p>
          <div className={styles.scroll}>
            <table className={styles.plain} aria-label={t('golden.title')}>
              <thead>
                <tr>
                  <th scope="col">{t('golden.suite')}</th>
                  <th scope="col" className={styles.num}>
                    {t('golden.total')}
                  </th>
                  <th scope="col" className={styles.num}>
                    {t('golden.passedCount')}
                  </th>
                  <th scope="col">{t('golden.failedCases')}</th>
                </tr>
              </thead>
              <tbody>
                {result.results.map((r) => (
                  <tr key={r.suite}>
                    <th scope="row">{r.suite}</th>
                    <td className={styles.num}>{r.total}</td>
                    <td className={styles.num}>{r.passed}</td>
                    <td>{r.failedCases.length ? r.failedCases.join(', ') : '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {result.outcome === 'FAILED' && canRebaseline ? (
            <div className={staff.stack}>
              {asking ? (
                <>
                  <TextField
                    label={t('golden.reason')}
                    value={reason}
                    onChange={setReason}
                    multiline
                    minRows={2}
                  />
                  <div className={staff.row}>
                    <Button
                      variant="primary"
                      isLoading={rebaseline.isPending}
                      {...(reason.trim() ? {} : { disabledReason: t('common.reasonRequired') })}
                      onPress={() => {
                        rebaseline.mutate({
                          body: { artefactHash: hash, reason: reason.trim() },
                          key: crypto.randomUUID(),
                        });
                      }}
                    >
                      {t('golden.sendRebaseline')}
                    </Button>
                  </div>
                </>
              ) : (
                <div className={staff.row}>
                  <Button
                    variant="secondary"
                    onPress={() => {
                      setAsking(true);
                    }}
                  >
                    {t('golden.rebaseline')}
                  </Button>
                </div>
              )}
              {rebaseline.isError ? (
                <ProblemBanner error={rebaseline.error} title={t('golden.failed')} />
              ) : null}
              {rebaseline.data ? (
                <p role="status">
                  {t('golden.rebaselineRequested', { status: rebaseline.data.status })}
                </p>
              ) : null}
            </div>
          ) : null}
        </>
      ) : null}
    </Section>
  );
}

function ReleaseDialog({
  name,
  item,
  onClose,
}: {
  name: ArtefactCommand;
  item: ArtefactItem;
  onClose: () => void;
}) {
  const { t } = useTranslation('rating');
  const run = useArtefactCommand();
  const [reason, setReason] = useState('');
  const [effectiveFrom, setEffectiveFrom] = useState('');
  const [touched, setTouched] = useState(false);
  const manifest = item.manifest;
  if (!manifest) return null;

  const key = name === 'cancel-schedule' ? 'cancelSchedule' : name;
  const reasonRequired = name === 'return' || name === 'rollback';
  const dateOk = name !== 'schedule' || effectiveFrom === '' || isDate(effectiveFrom);
  const reasonOk = !reasonRequired || reason.trim().length > 0;

  const body: Record<string, unknown> =
    name === 'rollback'
      ? {
          productCode: manifest.productCode,
          productVersion: manifest.productVersion,
          reason: reason.trim(),
        }
      : {
          artefactHash: manifest.artefactHash,
          ...(reason.trim() ? { reason: reason.trim() } : {}),
          ...(name === 'schedule' && effectiveFrom ? { effectiveFrom } : {}),
        };

  return (
    <CommandDialog
      title={t(`actions.${key}.title`)}
      lead={t(`actions.${key}.lead`, {
        artefact: `${manifest.artefactCode} ${manifest.label}`,
        product: `${manifest.productCode} ${manifest.productVersion}`,
      })}
      submitLabel={t(`actions.${key}.submit`)}
      doneLabel={t(`actions.${key}.done`)}
      tone={name === 'rollback' ? 'danger' : 'brand'}
      payload={{ name, body }}
      valid={reasonOk && dateOk}
      onInvalid={() => {
        setTouched(true);
      }}
      run={(k) => run.mutateAsync({ name, body, key: k })}
      isBusy={run.isPending}
      error={run.error}
      onClose={onClose}
    >
      {name === 'schedule' ? (
        <TextField
          label={t('actions.schedule.date')}
          placeholder="YYYY-MM-DD"
          value={effectiveFrom}
          onChange={setEffectiveFrom}
          errorMessage={touched && !dateOk ? t('actions.schedule.dateInvalid') : undefined}
        />
      ) : null}
      <TextField
        label={reasonRequired ? t('actions.reason') : t('actions.reasonOptional')}
        value={reason}
        onChange={setReason}
        multiline
        minRows={2}
        errorMessage={touched && !reasonOk ? t('common.reasonRequired') : undefined}
      />
    </CommandDialog>
  );
}
