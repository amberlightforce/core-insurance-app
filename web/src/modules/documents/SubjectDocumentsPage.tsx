import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { Banner } from '../../design-system';
import { LinkButton } from '../staff/LinkButton';
import { PageHeader } from '../staff/PageHeader';
import styles from '../staff/staff.module.css';
import { DocumentsTab } from './DocumentsTab';
import { subjectModules } from './api';

/** Documents about one object (doc.Document.listForObject). */
export function SubjectDocumentsPage() {
  const { t } = useTranslation('documents');
  const { module = '', type = '', id = '' } = useParams();
  const objectRef = `${module}/${type}/${id}`;
  // The API wants MODULE/Type/id with the module code in upper case (for example POL/Policy/<id>).
  const valid =
    (subjectModules as readonly string[]).includes(module) &&
    type.trim() !== '' &&
    id.trim() !== '';

  return (
    <div className={styles.page}>
      <PageHeader
        variant="landing"
        title={t('subject.title')}
        overline={t('overline')}
        description={objectRef}
        actions={
          <LinkButton variant="secondary" to="/documents">
            {t('another')}
          </LinkButton>
        }
      />
      {valid ? (
        <DocumentsTab subjectModule={module} subjectType={type} subjectId={id} />
      ) : (
        <Banner variant="warning" live="none" title={t('subject.invalidTitle')}>
          {t('subject.invalidBody', { modules: subjectModules.join(', ') })}
        </Banner>
      )}
    </div>
  );
}
