import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { apiRequest } from '../../../api/client';
import { useIdempotencyKey } from '../../../api/idempotency';
import type {
  ChangeSetValidation,
  ProductListItem,
  ProductVersionExportResponse,
} from '../../../api/types';
import { Banner, Button, Select, announce } from '../../../design-system';
import { ActionDialog } from '../../claims/ActionDialog';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { useProducts } from '../api';
import { useAbandonChangeSet, useImportSource, useRebaseChangeSet } from './api';
import styles from './authoring.module.css';
import { findingText } from './findingText';

interface Target {
  changeSetId: string;
  recordVersion: number;
}

const compare = (a: string, b: string) => {
  const [am = 0, an = 0] = a.split('.').map(Number);
  const [bm = 0, bn = 0] = b.split('.').map(Number);
  return am - bm || an - bn;
};

export function AbandonDialog({ target, onClose }: { target: Target; onClose: () => void }) {
  const { t } = useTranslation('products');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useAbandonChangeSet();
  return (
    <ActionDialog
      title={t('authoring.abandon.title')}
      lead={t('authoring.abandon.lead')}
      submitLabel={t('authoring.abandon.submit')}
      failedTitle={t('authoring.abandon.failed')}
      tone="danger"
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={onClose}
      onSubmit={() => {
        mutation.mutate(
          { request: target, key: keyFor(target) },
          {
            onSuccess: () => {
              release();
              announce(t('authoring.abandon.done'));
              onClose();
            },
          },
        );
      }}
    />
  );
}

/** Rebase onto a newer Locked version; a conflict (409) lists every JSON path changed on both sides and changes nothing. */
export function RebaseDialog({
  target,
  product,
  baseVersion,
  onClose,
}: {
  target: Target;
  product: string;
  baseVersion: string;
  onClose: () => void;
}) {
  const { t } = useTranslation('products');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useRebaseChangeSet();
  const products = useProducts();
  const newer = (
    (products.data?.items as ProductListItem[] | undefined)?.find((p) => p.code === product)
      ?.versions ?? []
  )
    .filter((v) => v.status === 'LOCKED' && compare(v.version, baseVersion) > 0)
    .map((v) => v.version);
  const [chosen, setChosen] = useState('latest');
  const request = { ...target, ...(chosen === 'latest' ? {} : { targetVersion: chosen }) };
  return (
    <ActionDialog
      title={t('authoring.rebase.title')}
      lead={t('authoring.rebase.lead', { version: baseVersion })}
      submitLabel={t('authoring.rebase.submit')}
      failedTitle={t('authoring.rebase.failed')}
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={onClose}
      onSubmit={() => {
        mutation.mutate(
          { request, key: keyFor(request) },
          {
            onSuccess: (res) => {
              release();
              announce(t('authoring.rebase.done', { version: res.changeSetState.baseVersion }));
              onClose();
            },
          },
        );
      }}
    >
      {newer.length === 0 && !products.isPending ? (
        <Banner
          variant="info"
          title={t('authoring.rebase.nothingNewer', { version: baseVersion })}
        />
      ) : (
        <Select
          label={t('authoring.rebase.target')}
          options={[
            { id: 'latest', label: t('authoring.rebase.latest') },
            ...newer.map((v) => ({ id: v, label: v })),
          ]}
          value={chosen}
          onChange={(v) => {
            setChosen(v ?? 'latest');
          }}
        />
      )}
    </ActionDialog>
  );
}

function Lint({ validation }: { validation: ChangeSetValidation }) {
  const { t } = useTranslation('products');
  if (validation.clean) return <Banner variant="success" title={t('authoring.lint.clean')} />;
  return (
    <Banner
      variant="warning"
      title={t('authoring.lint.count', { count: validation.findings.length })}
    >
      <ul>
        {validation.findings.map((f, i) => (
          <li key={`${f.code}-${String(i)}`}>
            <code>{f.code}</code> {findingText(t, f)}
          </li>
        ))}
      </ul>
    </Banner>
  );
}

/** Imports a YAML or JSON definition as a new draft (never a Locked version); «Check» is a dry run. */
export function ImportDialog({
  product,
  baseVersion,
  onClose,
  onImported,
}: {
  product: string;
  baseVersion: string;
  onClose: () => void;
  onImported: (changeSetId: string) => void;
}) {
  const { t } = useTranslation('products');
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useImportSource();
  const [source, setSource] = useState('');
  const [tried, setTried] = useState(false);
  const [checked, setChecked] = useState<ChangeSetValidation | null>(null);
  const [exportError, setExportError] = useState<unknown>(null);
  const request = { source, baseVersion };

  const run = async (dryRun: boolean) => {
    setTried(true);
    if (!source.trim()) return;
    try {
      const res = await mutation.mutateAsync({
        request,
        dryRun,
        key: keyFor({ ...request, dryRun }),
      });
      if (dryRun || !res.changeSet) {
        setChecked(res.validation);
        return;
      }
      release();
      onImported(res.changeSet.changeSetState.changeSetId);
    } catch {
      setChecked(null);
    }
  };

  const download = async () => {
    setExportError(null);
    try {
      const res = await apiRequest<ProductVersionExportResponse>(
        '/api/pfc/v1/product-versions/export',
        { query: { product, version: baseVersion, format: 'YAML' } },
      );
      const url = URL.createObjectURL(new Blob([res.source], { type: 'text/yaml' }));
      const a = document.createElement('a');
      a.href = url;
      a.download = `${product}-${baseVersion}.yaml`;
      a.click();
      URL.revokeObjectURL(url);
    } catch (e) {
      setExportError(e);
    }
  };

  return (
    <ActionDialog
      title={t('authoring.import.title')}
      lead={t('authoring.import.lead', { version: baseVersion })}
      submitLabel={t('authoring.import.submit')}
      failedTitle={t('authoring.import.failed')}
      isBusy={mutation.isPending}
      error={mutation.error}
      onClose={onClose}
      onSubmit={() => void run(false)}
    >
      <div className={styles.actionRow}>
        <Button variant="secondary" size="sm" onPress={() => void download()}>
          {t('authoring.import.download', { version: baseVersion })}
        </Button>
        <label className={styles.fileButton}>
          <span>{t('authoring.import.file')}</span>
          <input
            type="file"
            accept=".yaml,.yml,.json,text/yaml,application/json"
            onChange={(e) => {
              const file = e.target.files?.[0];
              if (file) {
                void file.text().then((s) => {
                  setSource(s);
                  setChecked(null);
                });
              }
            }}
          />
        </label>
      </div>
      {exportError ? (
        <ProblemBanner error={exportError} title={t('authoring.import.exportFailed')} />
      ) : null}
      <label className={styles.sourceLabel}>
        <span>{t('authoring.import.source')}</span>
        <textarea
          className={styles.source}
          value={source}
          spellCheck={false}
          aria-invalid={tried && !source.trim()}
          onChange={(e) => {
            setSource(e.target.value);
            setChecked(null);
          }}
        />
        {tried && !source.trim() ? (
          <span className={styles.removed}>{t('authoring.import.required')}</span>
        ) : null}
      </label>
      <div className={styles.actionRow}>
        <Button variant="secondary" isLoading={mutation.isPending} onPress={() => void run(true)}>
          {t('authoring.import.check')}
        </Button>
      </div>
      {checked ? <Lint validation={checked} /> : null}
    </ActionDialog>
  );
}
