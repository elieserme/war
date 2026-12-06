/**
 * The sync with the app in the background (13 §7): expo-background-task (BGTaskScheduler on iOS,
 * WorkManager on Android) runs it when the system lets it, about every 15 min at best, and never
 * after the app was killed by hand on iOS. It sends the queue and registers the device (the
 * closing of the cash warns about what is still here); it pulls only on Wi-Fi. It takes the
 * engine's lock as "task", so it never runs together with the app's sync, and it gives up
 * before the system's time is over.
 *
 * The session it syncs is the last one the app opened (activeSync): the database of that user
 * and company and the kept refresh token ("manter conectado"); without one it does nothing.
 */
import AsyncStorage from '@react-native-async-storage/async-storage';

import type {Db} from '../db/types';
import type {SyncEngine, SyncReport} from './engine';

export const TASK = 'decisao-sync';
const ACTIVE = 'decisao.activeSync';
/** iOS gives about 30 s */
export const TIME_LIMIT = 25_000;

export interface ActiveSync {
  companyId: string;
  userId: string;
}

export async function setActiveSync(active: ActiveSync | null): Promise<void> {
  try {
    if (active) await AsyncStorage.setItem(ACTIVE, JSON.stringify(active));
    else await AsyncStorage.removeItem(ACTIVE);
  } catch {
    // The task does nothing until the app opens again
  }
}

export async function getActiveSync(): Promise<ActiveSync | null> {
  try {
    const text = await AsyncStorage.getItem(ACTIVE);
    return text ? (JSON.parse(text) as ActiveSync) : null;
  } catch {
    return null;
  }
}

export interface BackgroundDeps {
  active: () => Promise<ActiveSync | null>;
  /** A session to call the API with (the kept refresh token): false when there is none */
  session: () => Promise<boolean>;
  open: (active: ActiveSync) => Promise<{db: Db; engine: SyncEngine; close: () => Promise<void>}>;
  /** On Wi-Fi (or a network that is not metered) */
  unmetered: () => Promise<boolean>;
  timeLimit?: number;
}

export type BackgroundOutcome = SyncReport['outcome'] | 'idle' | 'timeout';

/** One run of the task: what happened, for the result the system gets */
export async function backgroundSync(deps: BackgroundDeps): Promise<BackgroundOutcome> {
  const active = await deps.active();
  if (!active || !(await deps.session())) return 'idle';
  const {engine, close} = await deps.open(active);
  const pull = await deps.unmetered().catch(() => false);
  // The database closes when the sync ends, even after the time is over (the system may still let it)
  const run = engine.sync({pull}).finally(() => close().catch(() => undefined));
  run.catch(() => undefined);
  let timer: ReturnType<typeof setTimeout> | undefined;
  const limit = new Promise<'timeout'>((resolve) => {
    timer = setTimeout(() => resolve('timeout'), deps.timeLimit ?? TIME_LIMIT);
  });
  try {
    const result = await Promise.race([run, limit]);
    return result === 'timeout' ? 'timeout' : result.outcome;
  } finally {
    clearTimeout(timer);
  }
}
