import {migrate} from '../db/schema';
import {memoryDb} from '../db/testing';
import {listServiceOrders} from '../db/queries';
import type {Db} from '../db/types';
import {SyncEngine, type OutboxItem, type SyncHttp} from './engine';
import {read, upsert} from './mirror';
import {recordCustomer} from './partner';
import {keepHeading} from './sale';
import {localOrderPrint, provisionalOrderCode, recordServiceOrder, type OrderBody} from './serviceOrder';
import {answersBody} from '../shared/serviceOrder';
import {serviceOrderReceiptHtml} from '../shared/serviceOrderReceipt';
import type {ServiceOrder} from '../api/types';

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

test('an order opened offline carries the answers of the questionnaire, with the question and its type', async () => {
  const asked = [
    {id: 'q1', question: 'Liga?', answerType: 'yes_no' as const, options: [], required: true, position: 1, active: true},
    {id: 'q2', question: 'Cor', answerType: 'choice' as const, options: ['Preto', 'Branco'], required: false, position: 2, active: true},
    {id: 'q3', question: 'Observação', answerType: 'text' as const, options: [], required: false, position: 3, active: true},
  ];
  // q2 is read from the mirror (the wizard did not pass it)
  await upsert(db, 'service_order_question', asked[1]);
  const answers = answersBody(asked, {q1: 'não', q2: 'Branco', q3: '  '});
  const withAnswers = {...body('c1'), answers};
  const order = await recordServiceOrder(db, engine, {
    id: 'o1',
    body: withAnswers,
    userId: 'u2',
    deviceNumber: 14,
    now,
    questions: [asked[0]],
  });
  const expected = [
    {id: 'o1-answer-1', line: 1, questionId: 'q1', question: 'Liga?', answerType: 'yes_no', answer: 'Não'},
    {id: 'o1-answer-2', line: 2, questionId: 'q2', question: 'Cor', answerType: 'choice', answer: 'Branco'},
  ];
  expect(order.answers).toEqual(expected);
  // The detail reads the order kept here, with the answers
  expect((await read<ServiceOrder>(db, 'service_order', 'o1'))?.answers).toEqual(expected);
  // The API gets the answers as given (it keeps the question and the type itself)
  const [item] = await db.all<OutboxItem>("select * from outbox where kind = 'service_order'");
  expect(JSON.parse(item.body!)).toEqual({...withAnswers, id: 'o1', offlineAt: '2026-11-24T16:00:00.000Z'});
  expect(JSON.parse(item.body!).answers).toEqual([
    {questionId: 'q1', answer: 'Não'},
    {questionId: 'q2', answer: 'Branco'},
  ]);
  // And the provisional receipt shows them
  const print = await localOrderPrint(db, 'o1', {name: 'Loja A', document: '11222333000181'});
  expect(serviceOrderReceiptHtml(print!, true)).toContain('<span class="bold">Liga?</span> Não');

  // An order without answers (no questionnaire) keeps an empty list
  expect((await recordServiceOrder(db, engine, {id: 'o2', body: body('c1'), userId: 'u2', deviceNumber: 14, now})).answers).toEqual([]);
});
