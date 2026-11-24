/**
 * A customer registered on the phone without connection (13 §4.1, §4.3): kept in the local
 * database with the app's id and put in the queue before the sale or the order that uses it, so
 * it reaches the API first. The answer of the API takes its place when it arrives.
 */
import type {Partner} from '../api/types';
import type {Db} from '../db/types';
import type {SyncEngine} from './engine';
import {upsert} from './mirror';

export interface NewCustomer {
  id: string;
  personType: 'individual' | 'company';
  name: string;
  document: string | null;
  mobile: string | null;
}

export async function recordCustomer(db: Db, engine: SyncEngine, customer: NewCustomer): Promise<Partner> {
  const body = {...customer, isCustomer: true};
  const partner = {...body, active: true, isSupplier: false, provisional: true} as unknown as Partner;
  await db.transaction(async (tx) => {
    await upsert(tx, 'partner', partner as unknown as Record<string, unknown>);
    await engine.enqueue({kind: 'partner', entityId: customer.id, method: 'POST', path: '/partners', body}, tx);
  });
  return partner;
}
