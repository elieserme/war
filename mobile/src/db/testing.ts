/**
 * The local database of the tests: node:sqlite in memory behind the same Db as the app's
 * expo-sqlite (expo.ts), so the engine and the migrations run in Jest. Never imported by the app.
 */
import type {Db, Param} from './types';

interface Statement {
  run(...params: Param[]): {changes: number | bigint};
  all(...params: Param[]): unknown[];
  get(...params: Param[]): unknown;
}

interface DatabaseSync {
  exec(sql: string): void;
  prepare(sql: string): Statement;
  close(): void;
}

export function memoryDb(): Db & {close: () => void} {
  return testDb(':memory:');
}

export function testDb(path: string): Db & {close: () => void} {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const {DatabaseSync} = require('node:sqlite') as {DatabaseSync: new (path: string) => DatabaseSync};
  const sqlite = new DatabaseSync(path);
  // One transaction at a time, as expo-sqlite's exclusive transactions
  let chain: Promise<unknown> = Promise.resolve();
  const plain = (row: unknown) => (row ? {...(row as object)} : row);
  const db: Db & {close: () => void} = {
    async exec(sql) {
      sqlite.exec(sql);
    },
    async run(sql, params = []) {
      return {changes: Number(sqlite.prepare(sql).run(...params).changes)};
    },
    async all<T>(sql: string, params: Param[] = []) {
      return sqlite.prepare(sql).all(...params).map(plain) as T[];
    },
    async first<T>(sql: string, params: Param[] = []) {
      return (plain(sqlite.prepare(sql).get(...params)) ?? null) as T | null;
    },
    transaction<T>(fn: (tx: Db) => Promise<T>): Promise<T> {
      const next = chain.then(async () => {
        sqlite.exec('begin immediate');
        try {
          const result = await fn(db);
          sqlite.exec('commit');
          return result;
        } catch (error) {
          sqlite.exec('rollback');
          throw error;
        }
      });
      chain = next.catch(() => undefined);
      return next;
    },
    close: () => sqlite.close(),
  };
  return db;
}
