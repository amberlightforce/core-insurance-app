import { parseDate } from '@internationalized/date';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Button,
  DatePicker,
  EmptyState,
  KeyValueList,
  StatusPill,
  TextField,
  announce,
  textColumn,
  type DataColumn,
} from '../../../design-system';
import { PageHeader, Section } from '../../staff/PageHeader';
import { QueryView } from '../../staff/QueryView';
import { SimpleTable } from '../../staff/SimpleTable';
import styles from '../../staff/staff.module.css';
import { useFormat } from '../../staff/useFormat';
import { ActionDialog } from '../ActionDialog';
import {
  useCatAggregate,
  useCatEvents,
  useCloseCatEvent,
  useDeclareCatEvent,
  type CatEventAggregate,
  type CatEventView,
  type CatEventTotals,
} from './api';

const codePattern = /^[A-Z0-9][A-Z0-9_-]{1,31}$/;

function DeclareDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useDeclareCatEvent();
  const [code, setCode] = useState('');
  const [name, setName] = useState('');
  const [perils, setPerils] = useState('');
  const [region, setRegion] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [tried, setTried] = useState(false);
  const peril = perils
    .split(',')
    .map((p) => p.trim().toUpperCase())
    .filter(Boolean);
  const valid =
    codePattern.test(code.trim().toUpperCase()) &&
    name.trim() !== '' &&
    peril.length > 0 &&
    region.trim() !== '' &&
    from !== '';

  const submit = async () => {
    setTried(true);
    if (!valid) return;
    const request = {
      catCode: code.trim().toUpperCase(),
      name: name.trim(),
      perils: peril,
      region: region.trim(),
      windowFrom: `${from}T00:00:00Z`,
      ...(to ? { windowTo: `${to}T23:59:59Z` } : {}),
    };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('cat.declared', { code: request.catCode }));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };

  return (
    <ActionDialog
      title={t('cat.declare.title')}
      lead={t('cat.declare.lead')}
      submitLabel={t('cat.declare.submit')}
      failedTitle={t('cat.declare.failed')}
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    >
      <div className={styles.grid}>
        <TextField
          label={t('cat.declare.code')}
          mono
          isRequired
          value={code}
          onChange={setCode}
          {...(tried && !codePattern.test(code.trim().toUpperCase())
            ? { errorMessage: t('cat.declare.errors.code') }
            : {})}
        />
        <TextField
          label={t('cat.declare.name')}
          isRequired
          value={name}
          onChange={setName}
          {...(tried && !name.trim() ? { errorMessage: t('cat.declare.errors.name') } : {})}
        />
        <TextField
          label={t('cat.declare.perils')}
          helperText={t('cat.declare.perilsHelp')}
          isRequired
          value={perils}
          onChange={setPerils}
          {...(tried && peril.length === 0 ? { errorMessage: t('cat.declare.errors.perils') } : {})}
        />
        <TextField
          label={t('cat.declare.region')}
          isRequired
          value={region}
          onChange={setRegion}
          {...(tried && !region.trim() ? { errorMessage: t('cat.declare.errors.region') } : {})}
        />
        <DatePicker
          label={t('cat.declare.from')}
          isRequired
          value={from ? parseDate(from) : null}
          onChange={(v) => {
            setFrom(v ? v.toString() : '');
          }}
          {...(tried && !from ? { errorMessage: t('cat.declare.errors.from') } : {})}
        />
        <DatePicker
          label={t('cat.declare.to')}
          value={to ? parseDate(to) : null}
          onChange={(v) => {
            setTo(v ? v.toString() : '');
          }}
        />
      </div>
    </ActionDialog>
  );
}

function CloseDialog({ catCode, onClose }: { catCode: string; onClose: () => void }) {
  const { t } = useTranslation('claims');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useCloseCatEvent();
  const submit = async () => {
    const request = { catCode };
    try {
      await mutation.mutateAsync({ request, key: keyFor(request) });
      release();
      announce(t('cat.closed', { code: catCode }));
      onClose();
    } catch {
      // Shown in the dialog.
    }
  };
  return (
    <ActionDialog
      title={t('cat.close.title', { code: catCode })}
      lead={t('cat.close.lead')}
      submitLabel={t('cat.close.submit')}
      failedTitle={t('cat.close.failed')}
      tone="warning"
      isBusy={mutation.isPending}
      error={mutation.isError ? mutation.error : null}
      onSubmit={() => void submit()}
      onClose={onClose}
    />
  );
}

function TotalsLines({ totals }: { totals: CatEventTotals[] }) {
  const { t } = useTranslation('claims');
  const fmt = useFormat();
  return (
    <>
      {totals.map((row) => (
        <KeyValueList
          key={row.incurred.currency}
          items={[
            { id: 'count', label: t('cat.totals.claims'), value: String(row.claimCount) },
            { id: 'reserved', label: t('cat.totals.reserved'), value: fmt.money(row.reserved) },
            { id: 'paid', label: t('cat.totals.paid'), value: fmt.money(row.paid) },
            { id: 'open', label: t('cat.totals.openReserve'), value: fmt.money(row.openReserve) },
            { id: 'incurred', label: t('cat.totals.incurred'), value: fmt.money(row.incurred) },
          ]}
        />
      ))}
    </>
  );
}

function EventCard({
  event,
  onClose,
}: {
  event: CatEventAggregate;
  onClose: (code: string) => void;
}) {
  const { t } = useTranslation('claims');
  const fmt = useFormat();
  const lineRows = useMemo(
    () =>
      event.totalsByLine.flatMap((line) =>
        line.totals.map((tot) => ({
          id: `${line.lineOfBusiness}-${tot.incurred.currency}`,
          line: line.lineOfBusiness,
          tot,
        })),
      ),
    [event],
  );
  const columns = useMemo<DataColumn<(typeof lineRows)[number]>[]>(
    () => [
      textColumn('line', t('cat.columns.line'), (r) => r.line),
      textColumn('claims', t('cat.columns.claims'), (r) => String(r.tot.claimCount)),
      textColumn('paid', t('cat.columns.paid'), (r) => fmt.money(r.tot.paid)),
      textColumn('open', t('cat.columns.openReserve'), (r) => fmt.money(r.tot.openReserve)),
      textColumn('incurred', t('cat.columns.incurred'), (r) => fmt.money(r.tot.incurred)),
    ],
    [t, fmt],
  );
  return (
    <Section
      title={`${event.catCode} · ${event.name}`}
      count={event.claimCount}
      actions={
        event.status === 'OPEN' ? (
          <Button
            size="sm"
            variant="secondary"
            onPress={() => {
              onClose(event.catCode);
            }}
          >
            {t('cat.close.action')}
          </Button>
        ) : (
          <StatusPill semantic="read-only" text={t('cat.statuses.CLOSED')} />
        )
      }
    >
      <div className={styles.stack}>
        {event.totalsByCurrency.length === 0 ? (
          <p className={styles.muted}>{t('cat.noClaims')}</p>
        ) : (
          <TotalsLines totals={event.totalsByCurrency} />
        )}
        {lineRows.length > 0 ? (
          <SimpleTable
            aria-label={t('cat.byLine', { code: event.catCode })}
            columns={columns}
            data={lineRows}
            getRowId={(r) => r.id}
          />
        ) : null}
      </div>
    </Section>
  );
}

/** CAT event register and the aggregate view (totals of the tagged claims by currency and line of business). */
export function CatEventsPage() {
  const { t } = useTranslation('claims');
  const fmt = useFormat();
  const aggregate = useCatAggregate();
  const register = useCatEvents();
  const registerColumns = useMemo<DataColumn<CatEventView>[]>(
    () => [
      textColumn<CatEventView>('code', t('cat.columns.code'), (e) => e.catCode),
      textColumn<CatEventView>('name', t('cat.columns.name'), (e) => e.name, { size: 280 }),
      textColumn<CatEventView>('region', t('cat.columns.region'), (e) => e.region),
      textColumn<CatEventView>('perils', t('cat.columns.perils'), (e) => e.perils.join(', ')),
      textColumn<CatEventView>(
        'window',
        t('cat.columns.window'),
        (e) => `${fmt.date(e.windowFrom)} – ${e.windowTo ? fmt.date(e.windowTo) : t('cat.open')}`,
        { size: 240 },
      ),
      textColumn<CatEventView>('status', t('cat.columns.status'), (e) =>
        t(`cat.statuses.${e.status}`),
      ),
    ],
    [t, fmt],
  );
  const [declaring, setDeclaring] = useState(false);
  const [closing, setClosing] = useState<string | null>(null);

  return (
    <div className={styles.page}>
      <PageHeader
        overline={t('cat.overline')}
        title={t('cat.title')}
        actions={
          <Button
            onPress={() => {
              setDeclaring(true);
            }}
          >
            {t('cat.declare.action')}
          </Button>
        }
      />
      <Section title={t('cat.aggregate')} meta={t('cat.aggregateMeta')}>
        <QueryView query={aggregate}>
          {(data) =>
            data.events.length === 0 ? (
              <EmptyState
                kind="first-use"
                headingLevel={3}
                illustration={<></>}
                headline={t('cat.emptyTitle')}
                description={t('cat.emptyBody')}
              />
            ) : (
              <div className={styles.stack}>
                {data.events.map((e) => (
                  <EventCard key={e.catCode} event={e} onClose={setClosing} />
                ))}
              </div>
            )
          }
        </QueryView>
      </Section>
      <Section title={t('cat.register')} meta={t('cat.registerMeta')}>
        <QueryView query={register}>
          {(data) => (
            <SimpleTable<CatEventView>
              aria-label={t('cat.register')}
              columns={registerColumns}
              data={data.events}
              getRowId={(e) => e.catEventId}
            />
          )}
        </QueryView>
      </Section>
      {declaring ? (
        <DeclareDialog
          onClose={() => {
            setDeclaring(false);
          }}
        />
      ) : null}
      {closing ? (
        <CloseDialog
          catCode={closing}
          onClose={() => {
            setClosing(null);
          }}
        />
      ) : null}
    </div>
  );
}
