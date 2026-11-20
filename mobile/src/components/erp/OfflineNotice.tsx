/** "Sem conexão: dados de HH:MM" over data kept on the device when the API cannot be reached (07 §8). */
import React from 'react';

import Notice from './Notice';
import {NetworkError} from '../../api/errors';
import {useTranslation} from '../../hooks';
import {formatTime} from '../../shared/format';

export default function OfflineNotice({error, updatedAt}: {error: unknown; updatedAt: number}) {
  const {t} = useTranslation();
  if (!(error instanceof NetworkError) || !updatedAt) return null;
  return <Notice tone="warning" message={t('stock.offline', {time: formatTime(updatedAt)})} />;
}
