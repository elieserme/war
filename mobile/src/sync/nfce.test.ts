import {ApiError} from '../api/errors';
import type {FiscalDocument, SalesPrint} from '../api/types';
import {migrate} from '../db/schema';
import {memoryDb} from '../db/testing';
import type {Db} from '../db/types';
import {keyGroups, receiptHtml, saleReceiptHtml} from '../shared/receipt';
import {emptyCart} from '../shared/sale';
import {SyncEngine, type OutboxItem, type SyncHttp} from './engine';
import {upsert} from './mirror';
import {nfceAuto, setNfceAuto} from '../lib/nfcePreference';
import {keptNfce, nfceFailed, nfceMessage, nfceWaiting} from './nfce';
import {recordSale} from './sale';

// eslint-disable-next-line @typescript-eslint/no-require-imports
jest.mock('@react-native-async-storage/async-storage', () => require('@react-native-async-storage/async-storage/jest/async-storage-mock'));

const KEY = '35261212345678000199650010000000071000000071';

const doc = (saleId: string, status: FiscalDocument['status'], messages: FiscalDocument['messages'] = []): FiscalDocument =>
  ({
    id: 'd1',
    kind: 'nfce',
    environment: 'homologacao',
    sourceType: 'sales_order',
    sourceId: saleId,
    sourceCode: 'V-42',
    status,
    series: '1',
    number: status === 'authorized' ? '7' : null,
    accessKey: status === 'authorized' ? KEY : null,
    qrCode: null,
    consultUrl: null,
    messages,
    createdAt: '2026-11-24T15:00:01.000Z',
  }) as unknown as FiscalDocument;

let db: Db & {close: () => void};
let engine: SyncEngine;
let calls: string[];
let answer: (method: string, path: string) => unknown;
const now = new Date('2026-11-24T15:00:00.000Z');
const http: SyncHttp = {
  request: async <T,>(method: string, path: string) => {
    calls.push(`${method} ${path}`);
    return answer(method, path) as T;
  },
  upload: async () => undefined as never,
};

beforeEach(async () => {
  db = memoryDb();
  await migrate(db);
  engine = new SyncEngine({db, http, platform: 'android', now: () => now});
  calls = [];
  answer = (_, path) => (path === '/sales-orders' ? {id: 'v1', code: 'V-42', status: 'completed'} : doc('v1', 'pending'));
  await upsert(db, 'store', {id: 's1', name: 'Centro'});
  await upsert(db, 'warehouse', {id: 'w1', storeId: 's1', code: 'PRI', name: 'Principal', isDefault: true, active: true});
  await upsert(db, 'product', {id: 'p1', name: 'Café', sku: 'CAF', kind: 'product', active: true, controlsStock: false});
});
afterEach(() => db.close());

const sell = (nfce: boolean) =>
  recordSale(db, engine, {
    id: 'v1',
    cart: {...emptyCart(), lines: [{key: 'a', productId: 'p1', name: 'Café', sku: 'CAF', allowFraction: false, quantity: '1', unitPrice: '10,00', discountPercent: ''}]},
    storeId: 's1',
    sellerId: 'u1',
    payments: [{paymentMethodId: 'm1', amount: '10.00', installments: 1, receivedAmount: null, authorizationCode: null, firstDueDate: null}],
    deviceNumber: 1,
    now,
    nfce,
  });

describe('the NFC-e of a sale kept on the phone', () => {
  it('goes behind the sale and its document is kept', async () => {
    await sell(true);
    const items = await db.all<OutboxItem>('select * from outbox order by seq');
    expect(items.map((i) => [i.kind, i.path])).toEqual([
      ['sales_order', '/sales-orders'],
      ['nfce', '/sales-orders/v1/nfce'],
    ]);
    await engine.push();
    expect(calls).toEqual(['POST /sales-orders', 'POST /sales-orders/v1/nfce']);
    const kept = await keptNfce(db, 'v1');
    expect(kept?.status).toBe('pending');
    expect(nfceWaiting(kept!)).toBe(true);
  });

  it('is not asked without the preference', async () => {
    await sell(false);
    expect(await db.all("select * from outbox where kind = 'nfce'")).toEqual([]);
  });

  it('waits for a sale the API refused and goes with its discard', async () => {
    answer = (_, path) => {
      if (path === '/sales-orders') throw new ApiError(422, {code: 'validation_failed', detail: 'Produto inativo.'} as never);
      return doc('v1', 'pending');
    };
    await sell(true);
    await engine.push();
    expect(calls).toEqual(['POST /sales-orders']);
    const [sale, nfce] = await db.all<OutboxItem>('select * from outbox order by seq');
    expect([sale.status, nfce.status]).toEqual(['conflict', 'pending']);
    await engine.discard(sale.id);
    expect(await db.all('select * from outbox')).toEqual([]);
  });

  it('issued already (the answer lost) is sent', async () => {
    answer = (_, path) => {
      if (path === '/sales-orders') return {id: 'v1', code: 'V-42'};
      throw new ApiError(409, {code: 'fiscal_document_exists', detail: 'A venda já tem uma NFC-e.'} as never);
    };
    await sell(true);
    await engine.push();
    expect((await db.all<OutboxItem>("select * from outbox where kind = 'nfce'"))[0].status).toBe('sent');
    expect(await keptNfce(db, 'v1')).toBeNull();
  });
});

test('the preference of the device and the messages of the SEFAZ', async () => {
  expect(await nfceAuto()).toBe(false);
  await setNfceAuto(true);
  expect(await nfceAuto()).toBe(true);
  const rejected = doc('v1', 'rejected', [
    {code: '778', description: 'NCM inexistente', correction: null},
    {code: 'timeout', description: 'Sem resposta', correction: null},
  ] as never);
  expect(nfceFailed(rejected)).toBe(true);
  expect(nfceMessage(rejected)).toBe('778: NCM inexistente · Sem resposta');
});

describe('the DANFE NFC-e', () => {
  const data = (nfce: boolean) =>
    ({
      company: {name: 'Mercado Bom', document: '12345678000199', email: null, phone: null, address: 'Rua A, 1'},
      store: {name: 'Centro', openingHours: null},
      customer: {name: 'José', document: '12345678909', email: null, phone: null, address: null},
      payments: [{method: 'Dinheiro', amount: '10.00', installments: 1, receivedAmount: null}],
      totalInWords: 'dez reais',
      order: {
        status: 'completed',
        code: 'V-42',
        completedAt: '2026-11-24T15:00:00Z',
        issueDate: '2026-11-24',
        subtotal: '10.00',
        discountAmount: '0.00',
        freightAmount: '0.00',
        otherAmount: '0.00',
        total: '10.00',
        changeAmount: '0.00',
        items: [{line: 1, description: 'Café', quantity: '1.0000', unitCode: 'UN', unitPrice: '10.00', discountAmount: '0.00', total: '10.00'}],
      },
      nfce: nfce
        ? {
            series: '1',
            number: '7',
            accessKey: KEY,
            qrCode: `https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p=${KEY}|3|2`,
            consultUrl: 'https://www.homologacao.nfce.fazenda.sp.gov.br/consulta',
            environment: 'homologacao',
            authorizedAt: '2026-11-24T15:00:05Z',
          }
        : null,
    }) as unknown as SalesPrint;

  it('has the key, the consumer, the number and the QR code', async () => {
    const html = await saleReceiptHtml(data(true));
    expect(html).toContain('DANFE NFC-e');
    expect(html).not.toContain('Não é documento fiscal');
    expect(html).toContain('EMITIDA EM AMBIENTE DE HOMOLOGAÇÃO');
    expect(html).toContain(keyGroups(KEY));
    expect(keyGroups(KEY)).toBe('3526 1212 3456 7800 0199 6500 1000 0000 0710 0000 0071');
    expect(html).toContain('CONSUMIDOR CPF 123.456.789-09 José');
    expect(html).toContain('NFC-e nº 7 Série 1');
    expect(html).toContain('<div class="qr"><svg');
  });

  it('says when the NFC-e was issued in contingency', async () => {
    const print = data(true);
    expect(await saleReceiptHtml(print)).not.toContain('CONTINGÊNCIA');
    (print.nfce as {contingency?: boolean}).contingency = true;
    expect(await saleReceiptHtml(print)).toContain('EMITIDA EM CONTINGÊNCIA');
  });

  it('without the NFC-e is the receipt that is not fiscal', () => {
    const html = receiptHtml(data(false));
    expect(html).toContain('Não é documento fiscal');
    expect(html).not.toContain('DANFE');
    expect(html).not.toContain('<svg');
  });
});
