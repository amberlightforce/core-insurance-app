import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useIdempotencyKey } from '../../../api/idempotency';
import {
  Banner,
  Button,
  FileUpload,
  Select,
  TextField,
  announce,
  type UploadFile,
} from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import styles from '../../staff/staff.module.css';
import {
  statementFormats,
  useImportStatement,
  type ReconciliationBankResponse,
  type StatementFormat,
} from './api';

const maxBytes = 4_000_000;

function formatOf(name: string): StatementFormat | null {
  const lower = name.toLowerCase();
  if (lower.endsWith('.csv')) return 'CSV';
  if (lower.endsWith('.xml')) return 'CAMT053';
  return null;
}

/** Statement import: one camt.053 or CSV file of an own bank account. The file is read in the browser and sent as text. */
export function ImportSection({
  onImported,
}: {
  onImported: (response: ReconciliationBankResponse) => void;
}) {
  const { t } = useTranslation('billing');
  const { keyFor, release } = useIdempotencyKey();
  const [bankAccount, setBankAccount] = useState('');
  const [format, setFormat] = useState<StatementFormat>('CSV');
  const [content, setContent] = useState<string | null>(null);
  const [file, setFile] = useState<UploadFile | null>(null);
  const [tried, setTried] = useState(false);
  const mutation = useImportStatement((response) => {
    release();
    onImported(response);
    announce(
      response.duplicate ? t('reconciliation.import.duplicate') : t('reconciliation.import.done'),
    );
  });

  const addFile = (files: File[]) => {
    const picked = files[0];
    if (!picked) return;
    const detected = formatOf(picked.name);
    if (detected) setFormat(detected);
    setFile({ id: picked.name, name: picked.name, size: picked.size, status: 'scanning' });
    void picked.text().then((text) => {
      setContent(text);
      setFile({ id: picked.name, name: picked.name, size: picked.size, status: 'done' });
    });
  };

  const submit = () => {
    setTried(true);
    if (bankAccount.trim() === '' || content === null) return;
    const request = { bankAccount: bankAccount.trim(), format, content };
    mutation.mutate({ request, key: keyFor(request) });
  };

  return (
    <form
      noValidate
      className={styles.stack}
      aria-label={t('reconciliation.import.title')}
      onSubmit={(event) => {
        event.preventDefault();
        submit();
      }}
    >
      <p className={styles.muted}>{t('reconciliation.import.intro')}</p>
      <div className={styles.grid}>
        <TextField
          label={t('reconciliation.import.bankAccount')}
          helperText={t('reconciliation.import.bankAccountHelp')}
          isRequired
          maxLength={40}
          value={bankAccount}
          onChange={setBankAccount}
          errorMessage={
            tried && bankAccount.trim() === ''
              ? t('reconciliation.import.bankAccountRequired')
              : undefined
          }
        />
        <Select
          label={t('reconciliation.import.format')}
          value={format}
          onChange={(value) => {
            if (value) setFormat(value as StatementFormat);
          }}
          options={statementFormats.map((id) => ({
            id,
            label: t(`reconciliation.import.formats.${id}`),
          }))}
        />
      </div>
      <FileUpload
        label={t('reconciliation.import.file')}
        files={file ? [file] : []}
        allowsMultiple={false}
        maxFiles={1}
        maxSize={maxBytes}
        accept={['.csv', '.xml']}
        acceptLabel={t('reconciliation.import.accepted')}
        onAdd={addFile}
        onRemove={() => {
          setFile(null);
          setContent(null);
        }}
      />
      {tried && content === null ? (
        <Banner variant="warning" live="alert" title={t('reconciliation.import.fileRequired')} />
      ) : null}
      {mutation.isError ? (
        <ProblemBanner error={mutation.error} title={t('reconciliation.import.failed')} />
      ) : null}
      <div className={styles.actions}>
        <Button variant="primary" isLoading={mutation.isPending} onPress={submit}>
          {t('reconciliation.import.submit')}
        </Button>
      </div>
    </form>
  );
}
