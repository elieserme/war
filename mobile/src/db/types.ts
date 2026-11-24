/**
 * The local database of the app (13 §5.2), as the engine sees it: SQLite behind a few calls, so
 * the same code runs on expo-sqlite in the app (expo.ts) and on node:sqlite in the tests.
 */
export type Param = string | number | null;

export interface Db {
  /** Statements without parameters, separated by ";". */
  exec(sql: string): Promise<void>;
  run(sql: string, params?: Param[]): Promise<{changes: number}>;
  all<T>(sql: string, params?: Param[]): Promise<T[]>;
  first<T>(sql: string, params?: Param[]): Promise<T | null>;
  /** fn in one exclusive transaction: rolled back when it throws. */
  transaction<T>(fn: (tx: Db) => Promise<T>): Promise<T>;
}
