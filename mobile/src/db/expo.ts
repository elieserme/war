/**
 * The local database on the phone (13 §1, §6): one SQLCipher file per user and company, its key
 * (256 bits, made on the phone) in the SecureStore of this device only, never in a backup. The
 * pragma key comes before anything else, then WAL and the migrations.
 */
import * as Crypto from 'expo-crypto';
import * as SecureStore from 'expo-secure-store';
import * as SQLite from 'expo-sqlite';

import {migrate} from './schema';
import type {Db, Param} from './types';

const fileOf = (company: string, user: string) => `decisao-${company}-${user}.db`;
const keyOf = (company: string, user: string) => `decisao.dbkey.${company}.${user}`;
const KEY_OPTIONS: SecureStore.SecureStoreOptions = {keychainAccessible: SecureStore.WHEN_UNLOCKED_THIS_DEVICE_ONLY};

function randomHex(bytes: number): string {
  return Array.from(Crypto.getRandomBytes(bytes), (b) => b.toString(16).padStart(2, '0')).join('');
}

async function keyFor(company: string, user: string): Promise<string> {
  const name = keyOf(company, user);
  let key = await SecureStore.getItemAsync(name, KEY_OPTIONS);
  if (!key) {
    key = randomHex(32);
    await SecureStore.setItemAsync(name, key, KEY_OPTIONS);
  }
  return key;
}

type Native = Pick<SQLite.SQLiteDatabase, 'execAsync' | 'runAsync' | 'getAllAsync' | 'getFirstAsync'>;

function wrap(native: Native, transaction: Db['transaction']): Db {
  return {
    exec: (sql) => native.execAsync(sql),
    run: async (sql, params: Param[] = []) => ({changes: (await native.runAsync(sql, params)).changes}),
    all: <T>(sql: string, params: Param[] = []) => native.getAllAsync<T>(sql, params),
    first: <T>(sql: string, params: Param[] = []) => native.getFirstAsync<T>(sql, params),
    transaction,
  };
}

export interface LocalDb {
  db: Db;
  close: () => Promise<void>;
}

export async function openLocalDb(company: string, user: string): Promise<LocalDb> {
  const key = await keyFor(company, user);
  const native = await SQLite.openDatabaseAsync(fileOf(company, user));
  // SQLCipher: the raw key, before any other statement
  await native.execAsync(`pragma key = "x'${key}'"`);
  await native.execAsync('pragma journal_mode = wal');
  const db: Db = wrap(native, async <T>(fn: (tx: Db) => Promise<T>) => {
    let result!: T;
    await native.withExclusiveTransactionAsync(async (txn) => {
      result = await fn(wrap(txn, () => Promise.reject(new Error('nested transaction'))));
    });
    return result;
  });
  await migrate(db);
  return {db, close: () => native.closeAsync()};
}

/** Erases the database of the user in the company and its key (a disconnected device, 13 §4.4) */
export async function deleteLocalDb(company: string, user: string): Promise<void> {
  try {
    await SQLite.deleteDatabaseAsync(fileOf(company, user));
  } catch {
    // Not there
  }
  await SecureStore.deleteItemAsync(keyOf(company, user), KEY_OPTIONS);
}
