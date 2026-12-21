import {issueDay, localSchedule, localTerms} from './paymentPlan';
import {migrate} from '../db/schema';
import {memoryDb} from '../db/testing';
import type {Db} from '../db/types';
import type {SalesPrint} from '../api/types';
import {emptyCart, type Cart} from '../shared/sale';
import {SyncEngine, type OutboxItem, type SyncHttp} from './engine';
import {read, upsert} from './mirror';
import {keepHeading, localPrint, openSession, posMethods, provisionalCode, recordSale} from './sale';

let db: Db & {close: () => void};
let engine: SyncEngine;
const now = new Date('2026-11-24T15:00:00.000Z');
const http: SyncHttp = {request: async () => undefined as never, upload: async () => undefined as never};

beforeEach(async () => {
  db = memoryDb();
  await migrate(db);
  engine = new SyncEngine({db, http, platform: 'android', now: () => now});
  const rows: [string, Record<string, unknown>][] = [
    ['store', {id: 's1', name: 'Centro'}],
    ['warehouse', {id: 'w0', storeId: 's1', code: 'DEP', name: 'Depósito', isDefault: false, active: true}],
    ['warehouse', {id: 'w1', storeId: 's1', code: 'PRI', name: 'Principal', isDefault: true, active: true}],
    ['unit', {id: 'un', code: 'UN'}],
    ['product', {id: 'p1', name: 'Café', sku: 'CAF', kind: 'product', active: true, unitId: 'un', controlsStock: true}],
    ['product', {id: 'p2', name: 'Instalação', sku: 'SRV', kind: 'service', active: true, unitId: 'un', controlsStock: false}],
    ['stock_balance', {id: 'b1', productId: 'p1', warehouseId: 'w1', storeId: 's1', quantity: '1.0000', reserved: '0.0000', available: '1.0000', averageCost: null}],
    ['payment_method', {id: 'm2', name: 'Pix', kind: 'pix', active: true, availableInPos: true, sortOrder: 2}],
    ['payment_method', {id: 'm1', name: 'Dinheiro', kind: 'cash', active: true, availableInPos: true, sortOrder: 1}],
    ['payment_method', {id: 'm3', name: 'Boleto', kind: 'bank_slip', active: true, availableInPos: false, sortOrder: 0}],
    ['cash_session', {id: 'cs1', storeId: 's1', operatorId: 'u1', status: 'open'}],
    ['partner', {id: 'c1', name: 'José', document: '12345678909', email: 'jose@x.com', phone: null}],
  ];
  for (const [entity, row] of rows) await upsert(db, entity, row);
});
afterEach(() => db.close());

const cart = (): Cart => ({
  ...emptyCart(),
  customer: {id: 'c1', name: 'José', document: '12345678909'},
  discountPercent: '10',
  lines: [
    {key: 'a', productId: 'p1', name: 'Café', sku: 'CAF', allowFraction: false, quantity: '3', unitPrice: '19,90', discountPercent: '5'},
    {key: 'b', productId: 'p2', name: 'Instalação', sku: 'SRV', allowFraction: false, quantity: '1', unitPrice: '50,00', discountPercent: ''},
  ],
});

describe('a sale made on the phone', () => {
  it('knows the open session and the methods of the PDV', async () => {
    expect((await openSession(db, 's1', 'u1'))?.id).toBe('cs1');
    expect(await openSession(db, 's1', 'u2')).toBeNull();
    expect((await posMethods(db)).map((m) => m.id)).toEqual(['m1', 'm2']);
    expect(provisionalCode(14, 31)).toBe('M014-000031');
  });

  it('is kept with its code, its item in the queue and the balance taken', async () => {
    // 3 × 19.90 = 59.70 − 5% (2.99) = 56.71; + 50.00 = 106.71; − 10% general (10.67) = 96.04
    const payments = [{paymentMethodId: 'm1', amount: '96.04', installments: 1, receivedAmount: '100.00', authorizationCode: null, firstDueDate: null}];
    const order = await recordSale(db, engine, {id: 'v1', cart: cart(), storeId: 's1', sellerId: 'u1', payments, deviceNumber: 14, now});
    expect(order).toMatchObject({
      code: 'M014-000001',
      status: 'completed',
      subtotal: '109.70',
      discountAmount: '13.66',
      generalDiscountAmount: '10.67',
      total: '96.04',
      changeAmount: '3.96',
      cashSessionId: 'cs1',
      warehouseId: 'w1',
      issueDate: '2026-11-24',
      offlineAt: '2026-11-24T15:00:00.000Z',
    });
    expect(order.items.map((i) => [i.line, i.unitCode, i.quantity, i.discountAmount, i.apportionedDiscount, i.total])).toEqual([
      [1, 'UN', '3.0000', '2.99', '5.67', '56.71'],
      [2, 'UN', '1.0000', '0.00', '5.00', '50.00'],
    ]);
    // The stock goes below zero; the service has none
    expect(await read(db, 'stock_balance', 'b1')).toMatchObject({quantity: '-2.0000', available: '-2.0000'});
    expect(await db.first("select count(*) as n from stock_balance where product_id = 'p2'")).toEqual({n: 0});
    const [item] = await db.all<OutboxItem>('select * from outbox');
    expect(item).toMatchObject({kind: 'sales_order', entity_id: 'v1', method: 'POST', path: '/sales-orders'});
    expect(JSON.parse(item.body!)).toEqual({
      id: 'v1',
      channel: 'mobile',
      storeId: 's1',
      customerId: 'c1',
      items: [
        {productId: 'p1', quantity: '3', unitPrice: '19.90', discountPercent: '5'},
        {productId: 'p2', quantity: '1', unitPrice: '50.00', discountPercent: '0'},
      ],
      discountPercent: '10.0000',
      payments,
      complete: true,
      provisionalCode: 'M014-000001',
      offlineAt: '2026-11-24T15:00:00.000Z',
    });
    // The next one takes the next number
    const two = await recordSale(db, engine, {
      id: 'v2',
      cart: {...emptyCart(), lines: [cart().lines[1]]},
      storeId: 's1',
      sellerId: 'u1',
      payments: [{...payments[0], amount: '50.00', receivedAmount: null}],
      deviceNumber: 14,
      now,
    });
    expect(two.code).toBe('M014-000002');
  });

  it('sends the lots of a tracked product when given (offline they may be missing)', async () => {
    const payments = [{paymentMethodId: 'm1', amount: '19.90', installments: 1, receivedAmount: null, authorizationCode: null, firstDueDate: null}];
    const line = {...cart().lines[0], quantity: '1', discountPercent: '', tracking: 'serial' as const, lots: [{code: 'SN-9', quantity: '1'}]};
    await recordSale(db, engine, {id: 'v1', cart: {...emptyCart(), lines: [line]}, storeId: 's1', sellerId: 'u1', payments, deviceNumber: 14, now});
    const [item] = await db.all<OutboxItem>('select * from outbox');
    expect(JSON.parse(item.body!).items).toEqual([{productId: 'p1', quantity: '1', unitPrice: '19.90', discountPercent: '0', lots: [{code: 'SN-9', quantity: '1'}]}]);
  });

  it('refuses payments that do not add up, and writes nothing', async () => {
    const payments = [{paymentMethodId: 'm1', amount: '1.00', installments: 1, receivedAmount: null, authorizationCode: null, firstDueDate: null}];
    await expect(recordSale(db, engine, {id: 'v1', cart: cart(), storeId: 's1', sellerId: 'u1', payments, deviceNumber: 14, now})).rejects.toThrow();
    expect(await read(db, 'sales_order', 'v1')).toBeNull();
    expect(await engine.counts()).toEqual({pending: 0, conflicts: 0});
  });

  it('prints the receipt of a sale not sent yet', async () => {
    const payments = [{paymentMethodId: 'm2', amount: '50.00', installments: 1, receivedAmount: null, authorizationCode: null, firstDueDate: null}];
    await recordSale(db, engine, {id: 'v1', cart: {...emptyCart(), lines: [cart().lines[1]]}, storeId: 's1', sellerId: 'u1', payments, deviceNumber: 3, now});
    // Before any receipt online: what the device knows
    const fallback = await localPrint(db, 'v1', {name: 'Loja A', document: '11222333000181'});
    expect(fallback).toMatchObject({
      company: {name: 'Loja A', document: '11222333000181'},
      store: {name: 'Centro'},
      customer: null,
      payments: [{method: 'Pix', amount: '50.00', installments: 1}],
      totalInWords: 'cinquenta reais',
    });
    expect(fallback?.order.code).toBe('M003-000001');
    // After one online, its heading
    const heading = {
      company: {name: 'Loja A Ltda', document: '11222333000181', address: 'Rua 1', email: null, phone: null},
      store: {name: 'Centro', address: 'Rua 2', document: null, email: null, phone: null, openingHours: '8h às 18h'},
      order: {storeId: 's1'},
    } as unknown as SalesPrint;
    await keepHeading(db, heading);
    expect((await localPrint(db, 'v1', {name: '', document: ''}))?.store.openingHours).toBe('8h às 18h');
    expect(await localPrint(db, 'nada', {name: '', document: ''})).toBeNull();
  });
});

it('keeps one reviewed offline schedule across a São Paulo day boundary and local receipt', async () => {
  const late = new Date('2026-11-25T02:59:00Z');
  expect(issueDay(late)).toBe('2026-11-24');
  await upsert(db, 'payment_method', {id: 'credit', name: 'Prazo', kind: 'store_credit', active: true, availableInPos: true, maxInstallments: 2});
  await upsert(db, 'payment_term', {id: 'term', name: '15/45', active: true, installments: [{days: 15, percent: 25}, {days: 45, percent: 75}]});
  const [term] = await localTerms(db);
  const schedule = localSchedule(term, '79.98', 2, issueDay(late))!;
  expect(schedule.map(due => [due.amount, due.dueDate])).toEqual([['20.00', '2026-12-09'], ['59.98', '2027-01-08']]);
  const payments = [{paymentMethodId: 'm2', amount: '16.06'}, {paymentMethodId: 'credit', amount: '79.98', installments: 2, schedule}];
  const input = {id: 'planned', cart: cart(), storeId: 's1', sellerId: 'u1', payments, deviceNumber: 14, now: late};
  await expect(recordSale(db, engine, {...input, now: new Date('2026-11-25T03:00:00Z')})).rejects.toThrow('vencimentos');
  await expect(recordSale(db, engine, {...input, nfce: true})).rejects.toThrow('vencimentos');
  expect(await db.all('select * from outbox')).toHaveLength(0);
  const saved = await recordSale(db, engine, input);
  expect(saved).toMatchObject({issueDate: '2026-11-24', schedule, scheduleApplied: true, code: 'M014-000001'});
  const print = await localPrint(db, input.id, {name: 'Loja', document: ''});
  expect(print?.order.schedule).toEqual(schedule);
  const outbox = await db.all<OutboxItem>('select * from outbox');
  expect(outbox).toHaveLength(1);
  expect(JSON.parse(outbox[0].body!)).toMatchObject({
    id: input.id, payments, conditions: {paymentTermId: term.id}, offlineAt: late.toISOString(),
  });
});
