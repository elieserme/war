import forge from 'node-forge';
import {issueDay, localSchedule} from './paymentPlan';
import {ApiError, NetworkError} from '../api/errors';
import {getMeta, migrate, MIGRATIONS, setMeta} from '../db/schema';
import {memoryDb, testDb} from '../db/testing';
import {mkdtempSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {openCertificate} from '../shared/certificate';
import {receiptHtml} from '../shared/receipt';
import {keepCertificate} from './contingency';
import {SyncEngine, type SyncHttp} from './engine';
import {upsert} from './mirror';
import {keptNfce} from './nfce';
import {digest} from './nfceXml';
import {recordSale, type OfflineSale} from './sale';
import {refreshSigned, followSigned, hasUnsent, prepare, signedPrint, terminal} from './signed';
import {uuid7} from './uuid7';

const cnpj = '11222333000181';
const now = new Date('2026-12-18T01:30:00Z');
const address = {name: 'Rua A & B', number: '10', district: 'Centro', city: 'São Paulo', municipality: '', zip: '01001000'};

function credential() {
  const keys = forge.pki.rsa.generateKeyPair({bits: 2048});
  const cert = forge.pki.createCertificate();
  cert.publicKey = keys.publicKey;
  cert.serialNumber = '01';
  cert.validity.notBefore = new Date('2026-01-01');
  cert.validity.notAfter = new Date('2027-12-31');
  cert.setSubject([{name: 'commonName', value: 'Teste'}]);
  cert.setIssuer(cert.subject.attributes);
  const {create, Class, Type, oidToDer, toDer} = forge.asn1;
  const otherName = create(Class.CONTEXT_SPECIFIC, 0, true, [
    create(Class.UNIVERSAL, Type.OID, false, oidToDer('2.16.76.1.3.3').getBytes()),
    create(Class.CONTEXT_SPECIFIC, 0, true, [create(Class.UNIVERSAL, Type.UTF8, false, cnpj)]),
  ]);
  cert.setExtensions([{id: '2.5.29.17', value: toDer(create(Class.UNIVERSAL, Type.SEQUENCE, true, [otherName])).getBytes()}]);
  cert.sign(keys.privateKey, forge.md.sha256.create());
  const pfx = forge.pkcs12.toPkcs12Asn1(keys.privateKey, [cert], 'test', {algorithm: '3des'});
  const opened = openCertificate(forge.util.encode64(toDer(pfx).getBytes()), 'test', cnpj, now);
  const fingerprint = forge.md.sha256.create().update(toDer(forge.pki.certificateToAsn1(cert)).getBytes()).digest().toHex().toUpperCase();
  return {opened, fingerprint, publicKey: keys.publicKey};
}

const cert = credential();
const store = uuid7();
const series = uuid7();
const central = uuid7();
const product = uuid7();
const base = '/fiscal/establishments/' + store;
const template = {name: 'Café & leite', sku: 'CAF', unit: 'UN', ncm: '19059090', origin: 0, cfop: '5102', csosn: '102', pis: '07', cofins: '07'};

describe('SP65 terminal', () => {
  let db: ReturnType<typeof memoryDb>;
  let engine: SyncEngine;
  let sale: OfflineSale;
  let profile: Record<string, unknown>;
  let route: (path: string, body: unknown) => unknown;
  const http: SyncHttp = {
    request: async <T,>(method: string, path: string, options?: {body?: unknown}) => {
      if (path.endsWith('/offline-profile')) return profile as T;
      if (path === base) return {series: [{id: central, model: 65, environment: 'homologation'}]} as T;
      if (path.endsWith('/catalog')) return {revision: 1, date: '2026-12-17', items: {[product]: template}} as T;
      if (path === '/sales-orders') return {id: sale.id, code: 'V-42', status: 'completed'} as T;
      return route(path, options?.body) as T;
    },
    upload: async () => undefined as never,
  };
  const restart = () => new SyncEngine({db, http, platform: 'android', now: () => now});
  beforeEach(async () => {
    db = memoryDb();
    await migrate(db);
    engine = restart();
    await keepCertificate(db, cert.opened);
    await upsert(db, 'cash_session', {id: 'session', storeId: store, operatorId: 'u1', status: 'open'});
    await upsert(db, 'warehouse', {id: 'w1', storeId: store, isDefault: true, active: true});
    await upsert(db, 'product', {id: product, ...template, kind: 'product', active: true, controlsStock: true});
    await upsert(db, 'payment_method', {id: 'cash', kind: 'cash', name: 'Dinheiro', active: true, availableInPos: true});
    profile = {storeId: store, seriesId: series, terminalId: await engine.deviceId(), series: 17, lastNumber: 4, revision: 1,
      fingerprint: cert.fingerprint, municipality: '3550308', regime: 'mei', legalName: 'Teste & Cia', cnpj, stateRegistration: '110042490114'};
    await prepare(db, http, store, series, central, address, now);
    sale = {id: uuid7(), now, deviceNumber: 1, sellerId: 'u1', storeId: store, nfce: true,
      signed: {offline: true, random: bytes => bytes.fill(7)},
      cart: {customer: {id: 'c1', name: 'Teste', document: '12345678909'}, discountPercent: '5',
        lines: [{key: 'a', productId: product, name: template.name, sku: template.sku, allowFraction: false,
          quantity: '2', unitPrice: '10,50', discountPercent: ''}]},
      payments: [{paymentMethodId: 'cash', amount: '19.95', installments: 1, receivedAmount: null, authorizationCode: null, firstDueDate: null}]};
  });
  afterEach(() => db.close());

  it('indexes a pre-existing archive on upgrade without changing its XML or queue', async () => {
    await recordSale(db, engine, sale);
    const key = 'sp65-doc:' + sale.id;
    const original = await getMeta(db, key);
    const old = memoryDb();
    try {
      for (const sql of MIGRATIONS.slice(0, 4)) await old.exec(sql);
      await old.exec('pragma user_version = 4');
      await setMeta(old, key, original);
      await setMeta(old, 'sp65-doc:' + uuid7(), JSON.stringify({note: {seriesId: uuid7(), number: 80}}));
      await old.run(`insert into outbox (id, seq, kind, entity_id, method, path, created_at)
        values ('q', 1, 'nfce', ?, 'POST', ?, ?)`, [sale.id, base + '/homologation/nfce/contingencies', now.toISOString()]);
      await migrate(old);
      expect(await getMeta(old, key)).toBe(original);
      expect(await old.first('select entity_id, status from outbox')).toEqual({entity_id: sale.id, status: 'pending'});
      expect(await old.first(`select max(json_extract(value,'$.note.number')) as last from meta
        where key glob 'sp65-doc:*' and json_extract(value,'$.note.seriesId') = ?`, [series])).toEqual({last: 5});
    } finally {
      old.close();
    }
  });

  it('restores the pending signed note from SQLite after a lost reply without repeating the sale', async () => {
    const directory = mkdtempSync(join(tmpdir(), 'signed-restore-'));
    const original = db;
    const requests = jest.spyOn(http, 'request');
    try {
      await upsert(db, 'stock_balance', {id: 'b', productId: product, warehouseId: 'w1', storeId: store,
        quantity: '10.0000', available: '10.0000'});
      const device = await engine.deviceId();
      await recordSale(db, engine, sale);
      const document = (await keptNfce(db, sale.id))!;
      const archived = JSON.parse((await getMeta(db, 'sp65-doc:' + sale.id))!).note;
      const sent: string[] = [];
      route = (path, body) => {
        expect(path).toBe(base + '/homologation/nfce/contingencies');
        sent.push(JSON.stringify(body));
        if (sent.length === 1) throw new NetworkError();
        return {id: document.id, saleId: sale.id, digest: digest((body as {signedXml: string}).signedXml), status: 'validated'};
      };
      await expect(engine.push()).rejects.toThrow(NetworkError);
      const queue = await engine.items();
      expect(queue.map(x => x.status).sort()).toEqual(['pending', 'sent']);
      const file = join(directory, 'restored.sqlite');
      await db.run('vacuum into ?', [file]);
      db = testDb(file);
      await migrate(db);
      engine = restart();
      expect(await db.first('pragma integrity_check')).toEqual({integrity_check: 'ok'});
      expect(await engine.deviceId()).toBe(device);
      expect(await engine.items()).toEqual(queue);
      expect(await keptNfce(db, sale.id)).toEqual(document);
      const balance = () => db.first("select json_extract(json,'$.quantity') as qty from stock_balance where id='b'");
      expect(await balance()).toEqual({qty: '8.0000'});
      await engine.push();
      expect(requests.mock.calls.filter(([, path]) => path === '/sales-orders')).toHaveLength(1);
      expect(sent).toEqual([JSON.stringify(archived), JSON.stringify(archived)]);
      expect(await hasUnsent(db)).toBe(false);
      expect(await hasUnsent(original)).toBe(true);
      expect(await balance()).toEqual({qty: '8.0000'});
      expect(await getMeta(db, 'sp65-number:' + series)).toBe('5');
      expect(await db.first('select count(*) as n from sales_order')).toEqual({n: 1});
    } finally {
      requests.mockRestore();
      if (db !== original) db.close();
      db = original;
      rmSync(directory, {recursive: true, force: true});
    }
  });

  it.each([false, true])('recovers the archive maximum after restart (acknowledged %s)', async acknowledged => {
    await recordSale(db, engine, sale);
    const key = 'sp65-doc:' + sale.id;
    const doc = (await keptNfce(db, sale.id))!;
    const original = JSON.parse((await getMeta(db, key))!).note;
    route = () => {
      if (!acknowledged) throw new NetworkError();
      return {id: doc.id, saleId: sale.id, digest: digest(original.signedXml), status: 'validated'};
    };
    if (acknowledged) await engine.push();
    else await expect(engine.push()).rejects.toThrow(NetworkError);
    const queue = await engine.items();
    await setMeta(db, 'sp65-number:' + series, acknowledged ? '2' : null);
    engine = restart();
    const next = {...sale, id: uuid7(), deviceNumber: 2, signed: {offline: true, random: (b: Uint8Array) => b.fill(8)}};
    await recordSale(db, engine, next);
    expect((await keptNfce(db, next.id))?.number).toBe('6');
    expect(await engine.items()).toEqual(expect.arrayContaining(queue));
    expect(JSON.parse((await getMeta(db, key))!)).toMatchObject({note: original, handedOff: acknowledged});
  });

  it('keeps the highest server number across a stale profile refresh', async () => {
    for (const lastNumber of [10, 2]) {
      profile.lastNumber = lastNumber;
      await prepare(db, http, store, series, central, address, now);
    }
    await recordSale(db, engine, sale);
    expect((await keptNfce(db, sale.id))?.number).toBe('11');
  });

  it.each(['999999999', '-1', '1.5', 'broken'])('blocks invalid or exhausted counter %s', async value => {
    await setMeta(db, 'sp65-number:' + series, value);
    await expect(recordSale(db, engine, sale)).rejects.toThrow('numeração');
    expect(await getMeta(db, 'sp65-number:' + series)).toBe(value);
    expect(await engine.items()).toEqual([]);
    expect(await keptNfce(db, sale.id)).toBeNull();
  });

  it('keeps the previous catalog when rules change between batches', async () => {
    const key = 'sp65-item:' + product;
    const previous = await getMeta(db, key);
    expect(previous).toBeTruthy();
    for (let i = 0; i < 250; i++)
      await upsert(db, 'product', {id: uuid7(), ...template, sku: 'SKU' + i, kind: 'product', active: true});
    let batches = 0;
    const changing: SyncHttp = {...http, request: async <T,>(method: string, path: string, options?: {body?: unknown}) => {
      if (!path.endsWith('/catalog')) return http.request<T>(method, path);
      expect((options?.body as string[]).length).toBeLessThanOrEqual(250);
      return {revision: 1, ruleRevision: ++batches, date: '2026-12-17', items: {}} as T;
    }};
    await expect(prepare(db, changing, store, series, central, address, now)).rejects.toThrow('perfil fiscal');
    expect(batches).toBe(2);
    expect(await getMeta(db, key)).toEqual(previous);
  });

  it.each([
    ['pix', 1, '20.00'], ['debit_card', 2, null], ['bank_slip', 1, null],
  ] as const)('rejects invalid %s before consuming the series', async (kind, installments, receivedAmount) => {
    await upsert(db, 'payment_method', {id: 'm', name: kind, kind, maxInstallments: 3, allowsChange: true,
      active: true, availableInPos: true});
    const payments = [{...sale.payments[0], paymentMethodId: 'm', installments, receivedAmount}];
    await expect(recordSale(db, engine, {...sale, payments})).rejects.toThrow('NFC-e');
    expect(await getMeta(db, 'sp65-number:' + series)).toBeNull();
    for (const table of ['sales_order', 'stock_balance', 'outbox']) expect(await db.all('select * from ' + table)).toEqual([]);
  });

  it('keeps the original payment names and change for reprinting', async () => {
    await upsert(db, 'payment_method', {id: 'cash', kind: 'cash', name: 'Dinheiro', allowsChange: true,
      active: true, availableInPos: true});
    await upsert(db, 'payment_method', {id: 'pix', kind: 'pix', name: 'Pix balcão', active: true, availableInPos: true});
    const payments = [{...sale.payments[0], id: uuid7(), amount: '9.95', receivedAmount: '10.00'},
      {...sale.payments[0], id: uuid7(), amount: '10.00', paymentMethodId: 'pix'}];
    await recordSale(db, engine, {...sale, payments});
    await upsert(db, 'payment_method', {id: 'pix', kind: 'pix', name: 'Renomeado', active: true, availableInPos: true});
    const print = (await signedPrint(db, sale.id))!;
    expect(print.order.changeAmount).toBe('0.05');
    expect(receiptHtml(print)).toContain('Pix balcão');
    expect(receiptHtml(print)).toContain('Troco');
  });

  it('rolls back stock, numbering, sale and queue when the profile is unusable', async () => {
    profile.terminalId = uuid7();
    await expect(prepare(db, http, store, series, central, address, now)).rejects.toThrow('terminal');
    expect((await terminal(db))?.profile.terminalId).toBe(await engine.deviceId());
    await expect(recordSale(db, engine, {...sale, now: new Date('2026-12-18T04:00:00Z')})).rejects.toThrow('catálogo');
    await keepCertificate(db, {...cert.opened, der: undefined});
    await expect(recordSale(db, engine, sale)).rejects.toThrow('A1');
    for (const table of ['sales_order', 'stock_balance', 'outbox']) expect(await db.all('select * from ' + table)).toEqual([]);
    expect(await getMeta(db, 'sp65-number:' + series)).toBeNull();
    expect(await getMeta(db, 'sale_sequence')).toBeNull();
  });

  it.each(['cash', 'bank_slip', 'store_credit'])('replays identical signed XML for %s after loss and reprints', async kind => {
    if (kind !== 'cash') {
      const installments = kind === 'bank_slip' ? [{days: 30, percent: 100}] : [{days: 15, percent: 25}, {days: 45, percent: 75}];
      const term = {id: uuid7(), name: 'Prazo', active: true, installments};
      await upsert(db, 'payment_term', term);
      await upsert(db, 'payment_method', {id: 'credit', name: kind, kind, maxInstallments: 2, active: true, availableInPos: true});
      sale.payments = [{...sale.payments[0], id: uuid7(), amount: '4.95'}, {id: uuid7(), paymentMethodId: 'credit', amount: '15.00',
        installments: installments.length, schedule: localSchedule(term, '15.00', 2, issueDay(now))!}];
    }
    await recordSale(db, engine, sale);
    const doc = (await keptNfce(db, sale.id))!;
    expect(doc.number).toBe('5');
    expect(doc.qrCode).toContain('|3|2|17|19.95|2|12345678909|');
    expect(receiptHtml((await signedPrint(db, sale.id))!)).toContain('Pendente de autorização');
    await expect(recordSale(db, engine, sale)).rejects.toThrow();
    expect(await getMeta(db, 'sp65-number:' + series)).toBe('5');
    for (const item of await engine.items()) expect(await engine.discard(item.id)).toBe(false);
    const sent: string[] = [];
    let xml = '';
    route = (path, body) => {
      expect(path).toBe(base + '/homologation/nfce/contingencies');
      sent.push(JSON.stringify(body));
      xml = (body as {signedXml: string}).signedXml;
      if (sent.length === 1) throw new NetworkError();
      return {id: doc.id, saleId: sale.id, digest: sent.length === 2 ? 'wrong' : digest(xml), status: 'validated'};
    };
    await expect(engine.push()).rejects.toThrow(NetworkError);
    expect(xml).toContain('<xNome>Teste &amp; Cia</xNome>');
    expect(xml).toContain('<vDesc>1.05</vDesc>');
    if (kind !== 'cash') {
      expect(xml).toContain('<indPag>0</indPag><tPag>01</tPag><vPag>4.95</vPag>');
      expect(xml).toContain('<indPag>1</indPag><tPag>' + (kind === 'bank_slip' ? '15' : '05') + '</tPag><vPag>15.00</vPag>');
      expect(xml).not.toContain('<card>');
    }
    expect(xml).toContain('<dhEmi>2026-12-17T22:30:00-03:00</dhEmi>');
    expect(xml).not.toContain('PRIVATE KEY');
    const signedInfo = xml.match(/<SignedInfo>.*?<\/SignedInfo>/)![0]
      .replace('<SignedInfo>', '<SignedInfo xmlns="http://www.w3.org/2000/09/xmldsig#">')
      .replace(/<(\w+) Algorithm="([^"]+)" \/>/g, '<$1 Algorithm="$2"></$1>');
    expect(cert.publicKey.verify(forge.md.sha1.create().update(signedInfo, 'utf8').digest().getBytes(),
      forge.util.decode64(xml.match(/<SignatureValue>([^<]+)/)![1]))).toBe(true);
    engine = restart();
    await engine.push();
    expect(await hasUnsent(db)).toBe(true);
    const conflict = (await engine.items()).find(x => x.status === 'conflict')!;
    await engine.retry(conflict.id);
    await engine.push();
    expect(await hasUnsent(db)).toBe(false);
    expect(sent).toHaveLength(3);
    expect(new Set(sent).size).toBe(1);
    await upsert(db, 'product', {id: product, name: 'Novo nome', active: true});
    const job = {documentId: doc.id, accessKey: doc.accessKey, authorizer: 'SP65', status: 'authorized', protocol: '123', checkedAt: now.toISOString()};
    const receipt = {id: doc.id, saleId: sale.id, digest: digest(xml), signedXml: xml, protocol: job.protocol};
    const review = {...job, status: 'review', code: '217', canRecheck: true};
    route = () => review;
    await followSigned(db, http);
    expect((await keptNfce(db, sale.id))?.status).toBe('error');
    route = () => ({...job, status: 'lookup'});
    await followSigned(db, http);
    expect((await keptNfce(db, sale.id))?.status).toBe('error');
    await db.run("update meta set value=json_set(value,'$.reviewAfter',0) where key like 'nfce:%'");
    await followSigned(db, http);
    expect((await keptNfce(db, sale.id))?.status).toBe('pending');
    expect((await keptNfce(db, sale.id))?.messages).toEqual([]);
    route = path => path.endsWith('/receipt') ? {...receipt, signedXml: xml + ' '} : job;
    await followSigned(db, http);
    expect((await keptNfce(db, sale.id))?.status).toBe('pending');
    route = path => path.endsWith('/receipt') ? receipt : job;
    await followSigned(db, http);
    const html = receiptHtml((await signedPrint(db, sale.id))!);
    expect(html).toContain('Protocolo 123');
    expect(html).toContain('Café &amp; leite');
    expect(html).not.toContain('Pendente de autorização');
    const later = new SyncEngine({db, http, platform: 'android', now: () => new Date('2027-02-01')});
    await later.purge();
    expect(receiptHtml((await signedPrint(db, sale.id))!)).toContain('Protocolo 123');
    const authorized = (await keptNfce(db, sale.id))!;
    route = () => ({...job, protocol: '456', status: 'cancelled', cancelStatus: 'cancelled', cancelProtocol: '135260000000002'});
    await expect(refreshSigned(db, http, authorized)).rejects.toThrow();
    route = () => ({...job, cancelStatus: 'lookup'});
    expect((await refreshSigned(db, http, authorized)).status).toBe('cancelling');
    route = () => ({...job, status: 'cancelled', cancelStatus: 'cancelled', cancelProtocol: '135260000000002'});
    await followSigned(db, http);
    expect(await keptNfce(db, sale.id)).toMatchObject({status: 'cancelled', protocol: job.protocol, cancelProtocol: '135260000000002'});
    expect((await signedPrint(db, sale.id))?.nfce).toBeFalsy();
  });

  it.each(['numbering_review_required', 'reservation_review_required'])('keeps %s in conflict without dispatching on restart', async code => {
    let seed = 12;
    await recordSale(db, engine, {...sale, signed: {offline: false, random: b => b.fill(++seed)}});
    const calls: string[] = [];
    route = (path, body) => {
      calls.push(path);
      if (code === 'reservation_review_required' && path.endsWith('/documents')) return body;
      throw new ApiError(409, {status: 409, code, detail: 'Revisão necessária.'});
    };
    await engine.push();
    await restart().push();
    expect(calls).toEqual(code === 'numbering_review_required'
      ? [base + '/simulation/documents']
      : [base + '/simulation/documents', expect.stringMatching(/\/events$/)]);
    expect((await engine.items()).filter(item => item.status === 'conflict')).toHaveLength(1);
    expect(await hasUnsent(db)).toBe(true);
  });

  it('keeps the central series and both operation IDs after losing the online dispatch reply', async () => {
    let seed = 12;
    await recordSale(db, engine, {...sale, signed: {offline: false, random: b => b.fill(++seed)}});
    const calls: string[] = [];
    let id = '';
    route = (path, body) => {
      calls.push(path + JSON.stringify(body));
      if (path.endsWith('/documents')) {
        const input = body as {id: string; seriesId: string};
        expect(input.seriesId).toBe(central);
        id = input.id;
        return body;
      }
      if (path.endsWith('/events')) return {id, saleId: sale.id, digest: 'A'.repeat(64), status: 'validated'};
      if (calls.length === 3) throw new NetworkError();
      return {documentId: id, authorizer: 'SP65', accessKey: '35' + '1'.repeat(42)};
    };
    await expect(engine.push()).rejects.toThrow(NetworkError);
    await restart().push();
    expect(calls.slice(0, 3)).toEqual(calls.slice(3));
    expect((await keptNfce(db, sale.id))?.status).toBe('pending');
    expect(await getMeta(db, 'sp65-number:' + series)).toBeNull();
  });
});
