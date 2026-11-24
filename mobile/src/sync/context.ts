/**
 * The context of the local database and its sync (hooks/useSync.tsx provides it), apart from the
 * provider so the data hooks (api/*.ts) read it without loading the native modules.
 */
import {createContext, useContext} from 'react';

import type {Db} from '../db/types';
import type {SyncEngine} from './engine';
import type {SyncState} from './service';

export interface SyncContextValue {
  /** The database of the session; null while it opens and when signed out */
  db: Db | null;
  engine: SyncEngine | null;
  state: SyncState | null;
  /** A sync now (after a screen wrote something) */
  wake: () => void;
  /** Closes and erases the database of the session (signing out, 13 §4.4) */
  erase: () => Promise<void>;
}

export const SyncContext = createContext<SyncContextValue>({db: null, engine: null, state: null, wake: () => {}, erase: async () => {}});

export function useSync(): SyncContextValue {
  return useContext(SyncContext);
}

/**
 * The database the screens read (13 §5.4): once the first load ended (syncedAt), else null and
 * the screens read the API as before. The queries that read it carry LOCAL in their key, so a
 * sync that brought something reads them again.
 */
export function useLocalDb(): Db | null {
  const {db, state} = useSync();
  return db && state?.syncedAt ? db : null;
}

export const LOCAL = 'local';

/** Without connection, as the last sync found (13 §5.4): the actions that need the API are off */
export function useOffline(): boolean {
  return useSync().state?.status === 'offline';
}
