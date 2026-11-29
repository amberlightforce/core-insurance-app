import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import { useQueryClient } from '@tanstack/react-query';

import { useIdempotencyKey } from '../../../api/idempotency';
import { Button, announce } from '../../../design-system';
import { ProblemBanner } from '../../staff/ProblemBanner';
import { changeSetKey, useCreateChangeSet } from './api';

/** Starts a draft change set from a Locked version and opens it in the editor (pfc.ChangeSet.create). */
export function StartDraftButton({ product, version }: { product: string; version: string }) {
  const { t } = useTranslation('products');
  const navigate = useNavigate();
  const client = useQueryClient();
  const { keyFor, release } = useIdempotencyKey();
  const mutation = useCreateChangeSet();
  const [failed, setFailed] = useState(false);
  const request = { productCode: product, baseVersion: version };
  return (
    <>
      <Button
        variant="primary"
        isLoading={mutation.isPending}
        onPress={() => {
          setFailed(false);
          mutation.mutate(
            { request, key: keyFor(request) },
            {
              onSuccess: (res) => {
                release();
                client.setQueryData(changeSetKey(res.changeSetState.changeSetId), res);
                announce(t('authoring.startDone'));
                void navigate(`/products/${product}/drafts/${res.changeSetState.changeSetId}`);
              },
              onError: () => {
                setFailed(true);
              },
            },
          );
        }}
      >
        {t('authoring.start', { version })}
      </Button>
      {failed ? <ProblemBanner error={mutation.error} title={t('authoring.startFailed')} /> : null}
    </>
  );
}
