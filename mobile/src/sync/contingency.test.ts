import forge from 'node-forge';

import {ApiError} from '../api/errors';
import type {FiscalDocument, NfceStation} from '../api/types';
import {getMeta, migrate} from '../db/schema';
import {memoryDb} from '../db/testing';
import type {Db} from '../db/types';
import {CertificateError, openCertificate, signer} from '../shared/certificate';
import {saleReceiptHtml} from '../shared/receipt';
import {emptyCart} from '../shared/sale';
import {
  accessKey,
  brasiliaText,
  certificateInfo,
  contingencyNote,
  forgetCertificate,
  keepCertificate,
  keyDigit,
  nfceOffline,
  qrCode,
  refreshStation,
  SINCE_KEY,
  unready,
} from './contingency';
import {SyncEngine, type OutboxItem, type SyncHttp} from './engine';
import {upsert} from './mirror';
import {keptNfce} from './nfce';
import {localPrint, recordSale} from './sale';

const CNPJ = '12345678000199';
const now = new Date('2026-12-15T13:20:30.250Z');

/** A certificate A1 as the AC gives it: "NAME:CNPJ" in the CN, the key and the certificate in a .pfx */
function pfx(cn: string, from: Date, until: Date, password = 'segredo') {
  const keys = forge.pki.rsa.generateKeyPair({bits: 1024, e: 0x10001});
  const cert = forge.pki.createCertificate();
  cert.publicKey = keys.publicKey;
  cert.serialNumber = '01';
  cert.validity.notBefore = from;
  cert.validity.notAfter = until;
  const attrs = [{name: 'commonName', value: cn}];
  cert.setSubject(attrs);
  cert.setIssuer(attrs);
  cert.sign(keys.privateKey, forge.md.sha256.create());
  const asn1 = forge.pkcs12.toPkcs12Asn1(keys.privateKey, [cert], password, {algorithm: '3des'});
  return {base64: forge.util.encode64(forge.asn1.toDer(asn1).getBytes()), publicKey: keys.publicKey};
}

const valid = pfx(`MERCADO BOM LTDA:${CNPJ}`, new Date('2026-01-01T00:00:00Z'), new Date('2027-12-31T00:00:00Z'));

const station: NfceStation = {
  id: 'dev-1',
  name: 'Celular android',
  series: 2,
  environment: 'homologacao',
  nextNumber: 5,
  cnpj: CNPJ,
  ufCode: 35,
  qrCodeUrl: 'https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode',
  consultUrl: 'https://www.homologacao.nfce.fazenda.sp.gov.br/consulta',
  available: true,
  reason: null,
  seenAt: '2026-12-15T13:00:00Z',
  createdAt: '2026-12-15T13:00:00Z',
};

describe('the access key and the QR code', () => {
  it('has the digit of module 11 (the example of the MOC)', () => {
    expect(keyDigit('5206043300991100250655012000000780026730161')).toBe(5);
    // A letter of the CNPJ weighs its code minus 48: B is 18, at the weight 2 is 36, the rest 3, the digit 8
    expect(keyDigit('B')).toBe(8);
    // A is 17: 34, the rest 1, the digit 0
    expect(keyDigit('A')).toBe(0);
  });

  it('is cUF, the month of Brasília, the CNPJ, 65, the series, the number, tpEmis 9, cNF and the digit', () => {
    // 01/12 00:30 UTC is still November in Brasília
    const key = accessKey(35, new Date('2026-12-01T00:30:00Z'), '12.ABC.345/01DE-35', 2, 5, '12345678');
    expect(key.slice(0, 43)).toBe('35261112ABC34501DE3565002000000005912345678');
    expect(key).toHaveLength(44);
    expect(Number(key[43])).toBe(keyDigit(key.slice(0, 43)));
    expect(brasiliaText(now)).toBe('2026-12-15T10:20:30-03:00');
  });

  it('signs the data of version 3 with the certificate', () => {
    const opened = openCertificate(valid.base64, 'segredo', CNPJ, now);
    const key = accessKey(35, now, CNPJ, 2, 5, '12345678');
    const qr = qrCode(station.qrCodeUrl!, key, 'homologacao', now, 1050, '123.456.789-09', signer(opened.key));
    const [base, p] = qr.split('?p=');
    expect(base).toBe(station.qrCodeUrl);
    const parts = p.split('|');
    expect(parts.slice(0, 7)).toEqual([key, '3', '2', '15', '10.50', '2', '12345678909']);
    const md = forge.md.sha1.create();
    md.update(parts.slice(0, 7).join('|'), 'utf8');
    expect(valid.publicKey.verify(md.digest().bytes(), forge.util.decode64(parts[7]))).toBe(true);
    // The consumer not identified
    const anonymous = qrCode('u', key, 'producao', now, 1050, '', () => 'S');
    expect(anonymous).toBe(`u?p=${key}|3|1|15|10.50|||S`);
  });
});

describe('the certificate A1', () => {
  it('opens with the password and is of the company', () => {
    const opened = openCertificate(valid.base64, 'segredo', '12.345.678/0002-80', now);
    expect(opened.info).toMatchObject({subject: `MERCADO BOM LTDA:${CNPJ}`, cnpj: CNPJ});
    expect(opened.key).toContain('BEGIN RSA PRIVATE KEY');
  });

  it('is refused with the wrong password, of another company or out of its validity', () => {
    expect(() => openCertificate(valid.base64, 'errada', CNPJ, now)).toThrow(CertificateError);
    expect(() => openCertificate(valid.base64, 'segredo', '99888777000166', now)).toThrow('não é do CNPJ da empresa');
    const old = pfx(`MERCADO BOM LTDA:${CNPJ}`, new Date('2024-01-01T00:00:00Z'), new Date('2025-01-01T00:00:00Z'));
    expect(() => openCertificate(old.base64, 'segredo', CNPJ, now)).toThrow('O certificado vale de 01/01/2024 a 01/01/2025.');
  });
});

describe('the NFC-e in contingency on the phone', () => {
  let db: Db & {close: () => void};
  let engine: SyncEngine;
  let calls: {method: string; path: string; body?: unknown}[];
  let answer: (method: string, path: string, body?: unknown) => unknown;
  const http: SyncHttp = {
    request: async <T,>(method: string, path: string, options?: {body?: unknown}) => {
      calls.push({method, path, body: options?.body});
      return answer(method, path, options?.body) as T;
    },
    upload: async () => undefined as never,
  };
  const tools = () => ({
    sign: signer(openCertificate(valid.base64, 'segredo', CNPJ, now).key),
    random: (bytes: Uint8Array) => bytes.fill(7),
  });
  const sell = (id: string, at = now, contingency = true) =>
    recordSale(db, engine, {
      id,
      cart: {
        ...emptyCart(),
        customer: {id: 'c1', name: 'José', document: '12345678909'} as never,
        lines: [{key: 'a', productId: 'p1', name: 'Café', sku: 'CAF', allowFraction: false, quantity: '1', unitPrice: '10,50', discountPercent: ''}],
      },
      storeId: 's1',
      sellerId: 'u1',
      payments: [{paymentMethodId: 'm1', amount: '10.50', installments: 1, receivedAmount: null, authorizationCode: null, firstDueDate: null}],
      deviceNumber: 1,
      now: at,
      nfce: true,
      contingency: contingency ? tools() : undefined,
    });
  const nfceBody = async (id: string) =>
    JSON.parse(
      (await db.first<OutboxItem>("select * from outbox where kind = 'nfce' and entity_id = ?", [id]))!.body as string,
    ) as {contingency?: Record<string, unknown>};

  beforeEach(async () => {
    db = memoryDb();
    await migrate(db);
    engine = new SyncEngine({db, http, platform: 'android', now: () => now});
    calls = [];
    answer = (_, path) => {
      if (path.startsWith('/fiscal/nfce-stations/')) return station;
      if (path === '/sales-orders') return {id: 'v1', code: 'V-42', status: 'completed'};
      return {id: 'd1', sourceId: 'v1', status: 'pending', contingency: true, createdAt: now.toISOString()};
    };
    await upsert(db, 'store', {id: 's1', name: 'Centro'});
    await upsert(db, 'product', {id: 'p1', name: 'Café', sku: 'CAF', kind: 'product', active: true, controlsStock: false});
  });
  afterEach(() => db.close());

  const ready = async () => {
    await keepCertificate(db, openCertificate(valid.base64, 'segredo', CNPJ, now));
    await refreshStation(db, http, 'dev-1', 'Celular android');
  };

  it('registers the phone as a PDV only with the certificate kept', async () => {
    expect(await refreshStation(db, http, 'dev-1', 'Celular')).toBeNull();
    expect(calls).toEqual([]);
    expect(await unready(db, now)).toContain('Guarde o certificado A1');
    await ready();
    expect(calls).toEqual([{method: 'PUT', path: '/fiscal/nfce-stations/dev-1', body: {name: 'Celular android'}}]);
    expect(await unready(db, now)).toBeNull();
    expect((await certificateInfo(db))?.cnpj).toBe(CNPJ);
    // A refusal keeps what was kept
    answer = () => {
      throw new ApiError(403, {code: 'forbidden', detail: 'Sem permissão.'} as never);
    };
    expect((await refreshStation(db, http, 'dev-1', 'Celular'))?.series).toBe(2);
    // Without the state's address of the QR code it cannot issue yet
    answer = () => ({...station, available: false, reason: 'Emita uma NFC-e online neste ambiente primeiro.'});
    await refreshStation(db, http, 'dev-1', 'Celular');
    expect(await unready(db, now)).toBe('Emita uma NFC-e online neste ambiente primeiro.');
  });

  it('the sync registers the PDV', async () => {
    await keepCertificate(db, openCertificate(valid.base64, 'segredo', CNPJ, now));
    answer = (method, path) => {
      if (path.startsWith('/sync/devices/')) return {number: 3};
      if (path.startsWith('/fiscal/nfce-stations/')) return station;
      return {changes: [], cursor: 'c1', more: false};
    };
    await engine.sync();
    const id = await engine.deviceId();
    expect(calls.map((c) => `${c.method} ${c.path}`)).toContain(`PUT /fiscal/nfce-stations/${id}`);
  });

  it('numbers the series of the phone, keys and signs the nota and puts it behind the sale', async () => {
    await ready();
    await sell('v1');
    const later = new Date(now.getTime() + 60_000);
    await sell('v2', later);
    const first = (await nfceBody('v1')).contingency!;
    const second = (await nfceBody('v2')).contingency!;
    expect(first).toMatchObject({station: 'dev-1', number: 5, code: '17901063', reason: 'Sem conexão com a internet no PDV'});
    expect(second.number).toBe(6);
    expect(first.issuedAt).toBe('2026-12-15T10:20:30-03:00');
    // The contingency began at the first nota without the internet
    expect(second.enteredAt).toBe('2026-12-15T10:20:30-03:00');
    expect(second.issuedAt).toBe('2026-12-15T10:21:30-03:00');
    const key = accessKey(35, now, CNPJ, 2, 5, first.code as string);
    expect(first.accessKey).toBe(key);
    expect(String(first.qrCode)).toContain(`?p=${key}|3|2|15|10.50|2|12345678909|`);

    // The card and the DANFE before the sync
    const doc = (await keptNfce(db, 'v1'))!;
    expect(nfceOffline(doc)).toBe(true);
    expect([doc.number, doc.series, doc.accessKey]).toEqual(['5', '2', key]);
    const print = (await localPrint(db, 'v1', {name: 'Mercado Bom', document: CNPJ}))!;
    expect(print.nfce).toMatchObject({accessKey: key, number: '5', series: '2', contingency: true});
    const html = await saleReceiptHtml(print, true);
    expect(html).toContain('DANFE NFC-e');
    expect(html).toContain('EMITIDA EM CONTINGÊNCIA<br>Pendente de autorização');
    expect(html).toContain('<div class="qr"><svg');

    // The sync: the sale, then its nota with the contingency; the API's document takes the place
    await engine.push();
    expect(calls.filter((c) => c.method === 'POST').map((c) => c.path)).toEqual([
      '/sales-orders',
      '/sales-orders/v1/nfce',
      '/sales-orders',
      '/sales-orders/v2/nfce',
    ]);
    expect(calls.find((c) => c.path === '/sales-orders/v1/nfce')?.body).toEqual({contingency: first});
    const answered = (await keptNfce(db, 'v1')) as FiscalDocument;
    expect([answered.status, answered.contingency]).toEqual(['pending', true]);
    // What was printed stays for the DANFE until the API's is authorized
    expect((await contingencyNote(db, 'v1'))?.accessKey).toBe(key);

    // Online again: the contingency ended; the next number never goes back
    await refreshStation(db, http, 'dev-1', 'Celular');
    expect(await getMeta(db, SINCE_KEY)).toBeNull();
    await sell('v3');
    expect((await nfceBody('v3')).contingency!.number).toBe(7);
  });

  it('without the certificate the nota waits for the connection', async () => {
    await sell('v1', now, false);
    expect(await nfceBody('v1')).toEqual({});
    await ready();
    await forgetCertificate(db);
    await sell('v2');
    expect(await nfceBody('v2')).toEqual({});
    expect(await keptNfce(db, 'v2')).toBeNull();
  });

  it('a sale discarded takes its nota printed and its number goes to be inutilized', async () => {
    await ready();
    await sell('v1');
    const sale = (await db.first<OutboxItem>("select * from outbox where kind = 'sales_order'"))!;
    await engine.discard(sale.id);
    expect(await contingencyNote(db, 'v1')).toBeNull();
    expect(await keptNfce(db, 'v1')).toBeNull();
    const [discard, ...rest] = await db.all<OutboxItem>("select * from outbox where status <> 'sent'");
    expect(rest).toEqual([]);
    expect([discard.kind, discard.path, JSON.parse(discard.body as string)]).toEqual([
      'nfce_discard',
      '/fiscal/nfce-stations/dev-1/discards',
      {environment: 'homologacao', number: 5},
    ]);
    // The sale made here is gone with it
    expect(await db.first("select * from sales_order where id = 'v1'")).toBeNull();
    answer = () => ({id: 'e1', kind: 'inutilization', status: 'pending'});
    await engine.push();
    expect(calls.at(-1)).toEqual({method: 'POST', path: '/fiscal/nfce-stations/dev-1/discards', body: {environment: 'homologacao', number: 5}});
    expect((await db.first<OutboxItem>('select * from outbox where id = ?', [discard.id]))?.status).toBe('sent');
  });

  it('the nota refused alone goes too; a number of a nota at the API is not inutilized', async () => {
    await ready();
    await sell('v1');
    // The sale arrived; the nota was refused (its answer lost, the API has it)
    answer = (_, path) => {
      if (path === '/sales-orders') return {id: 'v1', code: 'V-42', status: 'completed'};
      throw new ApiError(422, {code: 'fiscal_contingency_key', detail: 'A chave não confere.'} as never);
    };
    await engine.push();
    const nfce = (await db.first<OutboxItem>("select * from outbox where kind = 'nfce'"))!;
    expect(nfce.status).toBe('conflict');
    await engine.discard(nfce.id);
    answer = () => {
      throw new ApiError(409, {code: 'fiscal_number_used', detail: 'O número 5 da série 2 já é de uma NFC-e.'} as never);
    };
    await engine.push();
    expect((await db.first<OutboxItem>("select * from outbox where kind = 'nfce_discard'"))?.status).toBe('sent');
  });

  it('signing out anyway sends the numbers before the database is erased', async () => {
    await ready();
    await sell('v1');
    await sell('v2', new Date(now.getTime() + 1000));
    answer = () => ({id: 'e1', status: 'pending'});
    calls = [];
    await engine.releaseNumbers();
    expect(calls.map((c) => [c.path, (c.body as {number: number}).number])).toEqual([
      ['/fiscal/nfce-stations/dev-1/discards', 5],
      ['/fiscal/nfce-stations/dev-1/discards', 6],
    ]);
    expect(await db.all("select * from outbox where status <> 'sent'")).toEqual([]);
  });
});
