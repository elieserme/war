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

/** With the state of the sync: the screen renders again at every step of a sync (the queue, the menu) */
export function useSync(): SyncContextValue {
  return useContext(SyncContext);
}

/**
 * What the data hooks and most screens need of the sync, and nothing that changes at each of its
 * steps: a sync round moves the state several times, and every screen that read it would render
 * again each time.
 */
export interface SyncHandles {
  db: Db | null;
  engine: SyncEngine | null;
  /** The first load ended: the screens read the database */
  ready: boolean;
  /** The number of the device for the provisional codes (null until the first registration) */
  deviceNumber: number | null;
  wake: () => void;
  erase: () => Promise<void>;
}

export const SyncHandlesContext = createContext<SyncHandles>({db: null, engine: null, ready: false, deviceNumber: null, wake: () => {}, erase: async () => {}});

export function useSyncHandles(): SyncHandles {
  return useContext(SyncHandlesContext);
}

export const OfflineContext = createContext(false);

/**
 * The database the screens read (13 §5.4): once the first load ended (syncedAt), else null and
 * the screens read the API as before. The queries that read it carry LOCAL in their key, so a
 * sync that brought something reads them again.
 */
export function useLocalDb(): Db | null {
  const {db, ready} = useSyncHandles();
  return db && ready ? db : null;
}

export const LOCAL = 'local';

/** Without connection, as the last sync found (13 §5.4): the actions that need the API are off */
export function useOffline(): boolean {
  return useContext(OfflineContext);
}
