/**
 * "Sem conexão: dados de HH:MM" over data kept on the device: the API could not be reached for a
 * query kept on the device (07 §8), or the local database was last synced then (13 §5.4).
 */
import React from 'react';

import Notice from './Notice';
import {NetworkError} from '../../api/errors';
import {useTranslation} from '../../hooks';
import {useSync} from '../../sync/context';
import {formatTime} from '../../shared/format';

export default function OfflineNotice({error, updatedAt}: {error: unknown; updatedAt: number}) {
  const {t} = useTranslation();
  const {db, state} = useSync();
  if (db && state?.status === 'offline' && state.syncedAt) {
    return <Notice tone="warning" message={t('stock.offline', {time: formatTime(Date.parse(state.syncedAt))})} />;
  }
  if (!(error instanceof NetworkError) || !updatedAt) return null;
  return <Notice tone="warning" message={t('stock.offline', {time: formatTime(updatedAt)})} />;
}
