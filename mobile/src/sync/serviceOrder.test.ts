import {migrate} from '../db/schema';
import {memoryDb} from '../db/testing';
import {listServiceOrders} from '../db/queries';
import type {Db} from '../db/types';
import {SyncEngine, type OutboxItem, type SyncHttp} from './engine';
import {upsert} from './mirror';
import {recordCustomer} from './partner';
import {keepHeading} from './sale';
import {localOrderPrint, provisionalOrderCode, recordServiceOrder, type OrderBody} from './serviceOrder';

let db: Db & {close: () => void};
let engine: SyncEngine;
const now = new Date('2026-11-24T16:00:00.000Z');
const http: SyncHttp = {request: async () => undefined as never, upload: async () => undefined as never};

beforeEach(async () => {
  db = memoryDb();
  await migrate(db);
  engine = new SyncEngine({db, http, platform: 'android', now: () => now});
  await upsert(db, 'store', {id: 's1', name: 'Centro'});
});
afterEach(() => db.close());

const body = (customerId: string): OrderBody => ({
  customerId,
  contactPhone: '11988887777',
  storeId: 's1',
  priority: 'urgent',
  serviceLocation: 'store',
  promisedAt: '2026-11-27T21:00:00.000Z',
  technicianId: 'u1',
  reportedIssue: 'Não liga',
  equipments: [{equipmentType: 'Celular', brand: 'Motorola', model: 'G8', serialNumber: null, imei: '359876543210987', accessories: 'Capa', condition: null}],
  items: [],
});

test('an order opened offline is kept after its new customer, found and printed', async () => {
  expect(provisionalOrderCode(14, 7)).toBe('M014-OS000007');
  await recordCustomer(db, engine, {id: 'c1', personType: 'individual', name: 'Ana', document: null, mobile: '11988887777'});
  const order = await recordServiceOrder(db, engine, {id: 'o1', body: body('c1'), userId: 'u2', deviceNumber: 14, now});
  expect(order).toMatchObject({code: 'M014-OS000001', status: 'open', attendantId: 'u2', technicianId: 'u1', openedAt: '2026-11-24T16:00:00.000Z'});
  // In the list of the technician, by the IMEI
  expect((await listServiceOrders(db, {statuses: ['open'], q: '359876', technicianId: 'u1'}, 0, 10)).rows.map((o) => o.id)).toEqual(['o1']);
  // The customer goes up first, then the order with offlineAt
  const items = await db.all<OutboxItem>('select * from outbox order by seq');
  expect(items.map((i) => i.kind)).toEqual(['partner', 'service_order']);
  expect(JSON.parse(items[1].body!)).toEqual({...body('c1'), id: 'o1', offlineAt: '2026-11-24T16:00:00.000Z'});
  expect((await recordServiceOrder(db, engine, {id: 'o2', body: body('c1'), userId: 'u2', deviceNumber: 14, now})).code).toBe('M014-OS000002');

  const print = await localOrderPrint(db, 'o1', {name: 'Loja A', document: '11222333000181'});
  expect(print).toMatchObject({
    company: {name: 'Loja A'},
    store: {name: 'Centro'},
    customer: {name: 'Ana', phone: '11988887777'},
    totalInWords: 'zero reais',
  });
  expect(print?.order.code).toBe('M014-OS000001');
  await keepHeading(db, {
    company: {name: 'Loja A Ltda', document: '1', address: 'Rua 1', email: null, phone: null},
    store: {name: 'Centro', address: null, document: null, email: null, phone: null, openingHours: '8h'},
    order: {storeId: 's1'},
  });
  expect((await localOrderPrint(db, 'o1', {name: '', document: ''}))?.company.name).toBe('Loja A Ltda');
  expect(await localOrderPrint(db, 'nada', {name: '', document: ''})).toBeNull();
});
