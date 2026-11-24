/** The state of the sync in words (13 §5.4), for the menu and the queue screen (SyncLine) */
import {formatTime} from '../shared/format';
import type {SyncState} from './service';

export function syncSummary(state: SyncState, t: (key: string, options?: object) => string): {text: string; tone: 'success' | 'warning' | 'danger' | 'gray'} {
  const time = state.syncedAt ? formatTime(Date.parse(state.syncedAt)) : null;
  const parts: string[] = [];
  let tone: 'success' | 'warning' | 'danger' | 'gray' = 'success';
  switch (state.status) {
    case 'syncing':
      parts.push(t('sync.syncing'));
      tone = 'gray';
      break;
    case 'starting':
      parts.push(t('sync.starting'));
      tone = 'gray';
      break;
    case 'offline':
      parts.push(time ? t('sync.offline', {time}) : t('sync.offlineNever'));
      tone = 'warning';
      break;
    default:
      if (time) parts.push(t('sync.synced', {time}));
  }
  if (state.pending) {
    parts.push(t('sync.pending', {count: state.pending}));
    if (tone === 'success') tone = 'warning';
  }
  if (state.conflicts) {
    parts.push(t('sync.conflicts', {count: state.conflicts}));
    tone = 'danger';
  }
  return {text: parts.join(' · '), tone};
}
