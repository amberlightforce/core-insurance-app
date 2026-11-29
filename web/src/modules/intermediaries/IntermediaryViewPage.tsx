import { Ban, CirclePause, CirclePlay, UserRound } from 'lucide-react';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';

import type { IntermediaryView } from '../../api/types';
import {
  Button,
  KeyValueList,
  Tabs,
  useTabSearchParam,
  type KeyValueItem,
  type TabItem,
} from '../../design-system';
import { TabEmpty } from '../party/tabs/shared';
import { PageHeader, Section } from '../staff/PageHeader';
import { QueryView } from '../staff/QueryView';
import styles from '../staff/staff.module.css';
import { useFormat } from '../staff/useFormat';
import { useIntermediary } from './api';
import { ActivateIntermediaryDialog, IntermediaryReasonDialog } from './IntermediaryActionDialogs';
import { IntermediaryStatusPill } from './StatusBadge';

type DialogKind = 'activate' | 'suspend' | 'terminate' | null;

/** The parent in the hierarchy (REQ-PTY-193) as a link to its own file; a short id until it loads. */
function ParentLink({ parentId }: { parentId: string }) {
  const query = useIntermediary(parentId);
  const parent = query.data?.intermediary;
  return (
    <Link to={`/intermediaries/${parentId}`}>{parent ? parent.name : parentId.slice(0, 8)}</Link>
  );
}

function Details({ view }: { view: IntermediaryView }) {
  const { t } = useTranslation('intermediaries');
  const navigate = useNavigate();
  const fmt = useFormat();
  const [dialog, setDialog] = useState<DialogKind>(null);
  const [tab, setTab] = useTabSearchParam('tab', 'overview');
  const open = (which: DialogKind) => () => {
    setDialog(which);
  };
  const tabItems = useMemo<TabItem[]>(
    () => [
      { id: 'overview', label: t('view.tabs.overview') },
      { id: 'codes', label: t('view.tabs.codes') },
      { id: 'hierarchy', label: t('view.tabs.hierarchy') },
      { id: 'appointments', label: t('view.tabs.appointments') },
    ],
    [t],
  );

  const identity: KeyValueItem[] = [
    { id: 'party', label: t('view.fields.party'), value: view.partyNumber, kind: 'mono' },
    {
      id: 'type',
      label: t('view.fields.type'),
      value: t(`type.${view.intermediaryType}`, { defaultValue: view.intermediaryType }),
    },
    {
      id: 'status',
      label: t('view.fields.status'),
      value: <IntermediaryStatusPill status={view.status} />,
    },
    { id: 'validFrom', label: t('view.fields.validFrom'), value: fmt.date(view.validFrom) },
  ];
  const register: KeyValueItem[] = [
    {
      id: 'number',
      label: t('view.fields.registerNumber'),
      value: view.registerNumber,
      kind: 'mono',
    },
    {
      id: 'registerStatus',
      label: t('view.fields.registerStatus'),
      value: t(`register.${view.registerStatus}`, { defaultValue: view.registerStatus }),
    },
  ];
  const authorities: KeyValueItem[] = (
    ['collectPremium', 'issueCoverNotes', 'bindWithinAuthority', 'serviceOnly'] as const
  ).map((key) => ({
    id: key,
    label: t(`authority.${key}`),
    value: view.authorities[key] ? t('yes') : t('no'),
  }));

  return (
    <div className={styles.page}>
      <PageHeader
        overline={t('overline')}
        title={view.name}
        recordId={view.producerCode}
        subtitle={<IntermediaryStatusPill status={view.status} />}
        actions={
          <>
            <Button
              variant="secondary"
              icon={UserRound}
              onPress={() => {
                void navigate(`/parties/${view.partyId}`);
              }}
            >
              {t('view.openParty')}
            </Button>
            {view.status === 'ONBOARDING' ? (
              <Button variant="primary" icon={CirclePlay} onPress={open('activate')}>
                {t('activate.action')}
              </Button>
            ) : null}
            {view.status === 'ACTIVE' ? (
              <Button variant="secondary" icon={CirclePause} onPress={open('suspend')}>
                {t('suspend.action')}
              </Button>
            ) : null}
            {view.status !== 'TERMINATED' ? (
              <Button variant="danger" icon={Ban} onPress={open('terminate')}>
                {t('terminate.action')}
              </Button>
            ) : null}
          </>
        }
      />
      <Tabs
        aria-label={t('view.tabs.label')}
        items={tabItems}
        {...(tab ? { selectedKey: tab } : {})}
        onSelectionChange={setTab}
      >
        {(item) =>
          item.id === 'codes' ? (
            <div className={styles.grid}>
              <Section title={t('view.sections.producerCode')}>
                <KeyValueList
                  aria-label={t('view.sections.producerCode')}
                  items={[
                    {
                      id: 'code',
                      label: t('view.fields.code'),
                      value: view.producerCode,
                      kind: 'mono',
                    },
                    {
                      id: 'codeStatus',
                      label: t('view.fields.codeStatus'),
                      value: <IntermediaryStatusPill status={view.producerCodeStatus} />,
                    },
                    {
                      id: 'from',
                      label: t('view.fields.validFrom'),
                      value: fmt.date(view.validFrom),
                    },
                  ]}
                />
              </Section>
              <Section title={t('view.sections.authorities')}>
                <KeyValueList aria-label={t('view.sections.authorities')} items={authorities} />
              </Section>
            </div>
          ) : item.id === 'hierarchy' ? (
            <Section title={t('view.sections.hierarchy')}>
              {view.parentIntermediaryId ? (
                <KeyValueList
                  aria-label={t('view.sections.hierarchy')}
                  items={[
                    {
                      id: 'parent',
                      label: t('view.fields.parent'),
                      value: <ParentLink parentId={view.parentIntermediaryId} />,
                    },
                  ]}
                />
              ) : (
                <TabEmpty title={t('view.noParent')} body={t('view.noParentBody')} />
              )}
            </Section>
          ) : item.id === 'appointments' ? (
            <Section title={t('view.sections.appointments')}>
              {/* TODO(hardening): list appointments by product once the API exposes them (REQ-PTY-204). */}
              <TabEmpty title={t('view.noAppointments')} body={t('view.noAppointmentsBody')} />
            </Section>
          ) : (
            <div className={styles.grid}>
              <Section title={t('view.sections.identity')}>
                <KeyValueList aria-label={t('view.sections.identity')} items={identity} />
              </Section>
              <Section title={t('view.sections.register')}>
                <KeyValueList aria-label={t('view.sections.register')} items={register} />
              </Section>
              <Section title={t('view.sections.cpd')}>
                {view.cpdStatus ? (
                  <KeyValueList
                    aria-label={t('view.sections.cpd')}
                    items={[
                      {
                        id: 'cpd',
                        label: t('view.fields.cpdStatus'),
                        value: <IntermediaryStatusPill status={view.cpdStatus} kind="cpd" />,
                      },
                    ]}
                  />
                ) : (
                  <p className={styles.muted}>{t('view.noCpd')}</p>
                )}
              </Section>
            </div>
          )
        }
      </Tabs>
      {dialog === 'activate' ? (
        <ActivateIntermediaryDialog
          intermediary={view}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
      {dialog === 'suspend' || dialog === 'terminate' ? (
        <IntermediaryReasonDialog
          mode={dialog}
          intermediary={view}
          onClose={() => {
            setDialog(null);
          }}
        />
      ) : null}
    </div>
  );
}

/** Intermediary file: register data, CPD, hierarchy, producer code with authorities, lifecycle actions with a reason. */
export function IntermediaryViewPage() {
  const { intermediaryId = '' } = useParams();
  const { t } = useTranslation('intermediaries');
  const query = useIntermediary(intermediaryId);
  return (
    <QueryView query={query} notFoundMessage={t('view.notFound')}>
      {(data) => <Details view={data.intermediary} />}
    </QueryView>
  );
}
