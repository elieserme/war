import {syncSummary} from './summary';
import type {SyncState} from './service';

jest.mock('../shared/format', () => ({formatTime: () => '10:30'}));

// The keys with their values, as the screens see them
const t = (key: string, options?: object) => `${key}${options ? JSON.stringify(options) : ''}`;
const state = (over: Partial<SyncState>): SyncState => ({
  status: 'synced',
  pending: 0,
  conflicts: 0,
  held: false,
  syncedAt: '2026-11-24T13:30:00.000Z',
  dataVersion: 'v1',
  deviceNumber: 14,
  ...over,
});

test('the state of the sync in one line', () => {
  expect(syncSummary(state({}), t)).toEqual({text: 'sync.synced{"time":"10:30"}', tone: 'success'});
  expect(syncSummary(state({status: 'offline', pending: 2}), t)).toEqual({
    text: 'sync.offline{"time":"10:30"} · sync.pending{"count":2}',
    tone: 'warning',
  });
  expect(syncSummary(state({status: 'offline', syncedAt: null}), t).text).toBe('sync.offlineNever');
  expect(syncSummary(state({conflicts: 1}), t)).toEqual({text: 'sync.synced{"time":"10:30"} · sync.conflicts{"count":1}', tone: 'danger'});
  expect(syncSummary(state({status: 'starting', syncedAt: null}), t)).toEqual({text: 'sync.starting', tone: 'gray'});
});
