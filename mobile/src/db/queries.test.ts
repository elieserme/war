import {upsert} from '../sync/mirror';
import {
  availability,
  listServiceOrders,
  partnerNames,
  productBalances,
  productByCode,
  searchCustomers,
  searchProducts,
  serviceOrderQuestions,
} from './queries';
import {migrate} from './schema';
import {memoryDb} from './testing';
import type {Db} from './types';

let db: Db & {close: () => void};

beforeEach(async () => {
  db = memoryDb();
  await migrate(db);
  const rows: [string, Record<string, unknown>][] = [
    ['store', {id: 's1', name: 'Centro'}],
    ['store', {id: 's2', name: 'Bairro'}],
    ['warehouse', {id: 'w1', storeId: 's1', code: 'PRI', name: 'Principal'}],
    ['warehouse', {id: 'w2', storeId: 's2', code: 'B', name: 'Bairro'}],
    ['product', {id: 'p1', name: 'Café Pilão 500 g', sku: 'CAF-500', barcode: '7891234567890', kind: 'product', active: true, minStock: '2.0000'}],
    ['product', {id: 'p2', name: 'Açúcar', sku: 'ACU', barcode: null, kind: 'product', active: true}],
    ['product', {id: 'p3', name: 'Café antigo', sku: 'CAF-OLD', kind: 'product', active: false}],
    ['product', {id: 'p4', name: 'Troca de tela', sku: 'SRV-1', kind: 'service', active: true}],
    ['stock_balance', {id: 'b1', productId: 'p1', warehouseId: 'w1', storeId: 's1', quantity: '10.0000', reserved: '1.0000', available: '9.0000', averageCost: null, lastMovementAt: null}],
    ['stock_balance', {id: 'b2', productId: 'p1', warehouseId: 'w2', storeId: 's2', quantity: '3.0000', reserved: '0.0000', available: '3.0000', averageCost: null, lastMovementAt: null}],
    ['partner', {id: 'c1', name: 'José da Silva', document: '12345678909', mobile: '(11) 98888-7777', active: true}],
    ['partner', {id: 'c2', name: 'Maria Souza', document: null, mobile: null, active: true}],
    ['partner', {id: 'c3', name: 'José Inativo', active: false}],
    ['service_order', {id: 'o1', number: 1, code: 'OS-000001', status: 'open', customerId: 'c1', technicianId: 'u1', promisedAt: '2026-11-26T12:00:00Z', equipments: [{brand: 'Motorola', model: 'G8', imei: '359876543210987'}]}],
    ['service_order', {id: 'o2', number: 2, code: 'OS-000002', status: 'in_progress', customerId: 'c2', technicianId: 'u2', promisedAt: '2026-11-25T12:00:00Z', equipments: []}],
    ['service_order_question', {id: 'q2', question: 'Cor', answerType: 'choice', options: ['Preto', 'Branco'], required: false, position: 2, active: true}],
    ['service_order_question', {id: 'q1', question: 'Liga?', answerType: 'yes_no', options: [], required: true, position: 1, active: true}],
    ['service_order_question', {id: 'q0', question: 'Antiga', answerType: 'text', options: [], required: true, position: 0, active: false}],
    ['service_order_question', {id: 'q3', question: 'Senha', answerType: 'text', options: [], required: false, position: 2, active: true}],
    ['service_order', {id: 'o3', number: 3, code: 'OS-000003', status: 'open', customerId: 'c2', technicianId: 'u1', promisedAt: null, equipments: []}],
  ];
  for (const [entity, row] of rows) await upsert(db, entity, row);
});
afterEach(() => db.close());

describe('the local reads', () => {
  it('searches the active products by any word, without accents', async () => {
    expect((await searchProducts(db, 'cafe 500', 'product', 0, 20)).rows.map((p) => p.id)).toEqual(['p1']);
    expect((await searchProducts(db, '', 'product', 0, 20)).rows.map((p) => p.id)).toEqual(['p2', 'p1']);
    expect((await searchProducts(db, 'acucar', 'product', 0, 20)).total).toBe(1);
    expect((await searchProducts(db, '', 'service', 0, 20)).rows.map((p) => p.id)).toEqual(['p4']);
    const page = await searchProducts(db, '', 'product', 1, 1);
    expect([page.total, page.rows.map((p) => p.id)]).toEqual([2, ['p1']]);
  });

  it('finds a product by the barcode or the SKU of the scanner', async () => {
    expect((await productByCode(db, ' 7891234567890 '))?.id).toBe('p1');
    expect((await productByCode(db, 'caf-500'))?.id).toBe('p1');
    expect(await productByCode(db, 'CAF-OLD')).toBeNull();
    expect(await productByCode(db, '')).toBeNull();
  });

  it('sums the available stock by store and lists the balances as the API', async () => {
    expect(await availability(db, ['p1', 'p2'], 's1')).toEqual({p1: 9});
    expect(await availability(db, ['p1'], null)).toEqual({p1: 12});
    const balances = await productBalances(db, 'p1');
    expect(balances).toHaveLength(2);
    expect(balances.find((b) => b.storeId === 's1')).toMatchObject({
      name: 'Café Pilão 500 g',
      sku: 'CAF-500',
      minStock: '2.0000',
      warehouseCode: 'PRI',
      warehouseName: 'Principal',
      available: '9.0000',
    });
    expect(await productBalances(db, 'nada')).toEqual([]);
  });

  it('searches the active customers by name, document or phone', async () => {
    expect((await searchCustomers(db, 'jose', 0, 20)).rows.map((p) => p.id)).toEqual(['c1']);
    expect((await searchCustomers(db, '98888', 0, 20)).rows.map((p) => p.id)).toEqual(['c1']);
    expect((await searchCustomers(db, '', 0, 20)).total).toBe(2);
    expect(await partnerNames(db, ['c1', 'c2', 'x'])).toEqual(new Map([['c1', 'José da Silva'], ['c2', 'Maria Souza']]));
  });

  it('lists the service orders by the promised date, by status, technician and text', async () => {
    const all = await listServiceOrders(db, {statuses: [], q: ''}, 0, 20);
    expect(all.rows.map((o) => o.id)).toEqual(['o2', 'o1', 'o3']);
    expect((await listServiceOrders(db, {statuses: ['open'], q: ''}, 0, 20)).rows.map((o) => o.id)).toEqual(['o1', 'o3']);
    expect((await listServiceOrders(db, {statuses: [], q: '', technicianId: 'u2'}, 0, 20)).rows.map((o) => o.id)).toEqual(['o2']);
    // The IMEI, the code and the customer's name
    expect((await listServiceOrders(db, {statuses: [], q: '3598765'}, 0, 20)).rows.map((o) => o.id)).toEqual(['o1']);
    expect((await listServiceOrders(db, {statuses: [], q: 'os-000003'}, 0, 20)).rows.map((o) => o.id)).toEqual(['o3']);
    expect((await listServiceOrders(db, {statuses: [], q: 'maria'}, 0, 20)).rows.map((o) => o.id)).toEqual(['o2', 'o3']);
  });

  it('reads the active questions of the questionnaire by position, then id', async () => {
    const questions = await serviceOrderQuestions(db);
    expect(questions.map((q) => q.id)).toEqual(['q1', 'q2', 'q3']);
    expect(questions[1]).toEqual({id: 'q2', question: 'Cor', answerType: 'choice', options: ['Preto', 'Branco'], required: false, position: 2, active: true});
  });
});
