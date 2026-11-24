import {migrate} from '../db/schema';
import {memoryDb} from '../db/testing';
import {searchCustomers} from '../db/queries';
import {SyncEngine, type OutboxItem, type SyncHttp} from './engine';
import {recordCustomer} from './partner';

test('a customer registered offline is found and waits in the queue', async () => {
  const db = memoryDb();
  await migrate(db);
  const http: SyncHttp = {request: async () => undefined as never, upload: async () => undefined as never};
  const engine = new SyncEngine({db, http, platform: 'ios'});
  const customer = {id: 'c9', personType: 'individual' as const, name: 'Ana Lúcia', document: null, mobile: '11988887777'};
  await recordCustomer(db, engine, customer);
  expect((await searchCustomers(db, 'ana lucia', 0, 10)).rows.map((p) => p.id)).toEqual(['c9']);
  const [item] = await db.all<OutboxItem>('select * from outbox');
  expect(item).toMatchObject({kind: 'partner', entity_id: 'c9', path: '/partners'});
  expect(JSON.parse(item.body!)).toEqual({...customer, isCustomer: true});
  db.close();
});
