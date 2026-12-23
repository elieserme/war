import {ApiError, NetworkError} from '../api/errors';
import type {FiscalDocument, SalesPrint} from '../api/types';
import type {Db} from '../db/types';
import {getMeta, setMeta} from '../db/schema';
import {checkTerminalCertificate, type OpenedCertificate} from '../shared/certificate';
import {cents} from '../shared/format';
import {brasiliaText, CERTIFICATE_KEY, randomCode, REASON} from './contingency';
import type {SyncEngine, SyncHttp} from './engine';
import {keepNfce, keptNfce, NFCE_KIND} from './nfce';
import {digest, signXml, TerminalError, type PaymentDetail, type Line, type Profile, type Address, type Template} from './nfceXml';
import {uuid7, type Random} from './uuid7';

const PROFILE = 'sp65-profile';
const archive = (sale: string) => 'sp65-doc:' + sale;
const root = (store: string) => '/fiscal/establishments/' + store;
const day = (now: Date) => brasiliaText(now).slice(0, 10);
const v7 = /^[\da-f]{8}-[\da-f]{4}-7[\da-f]{3}-[89ab][\da-f]{3}-[\da-f]{12}$/;
interface Setup {profile: Profile; central: string; address: Address; date: string; count: number}
interface Job {
  id: string; saleId: string; store: string; print: SalesPrint; payments?: PaymentDetail[];
  note?: {id: string; saleId: string; seriesId: string; terminalId: string; revision: number; number: number;
    numericCode: string; issuedAt: string; contingency: {enteredAt: string; reason: string}; issuerAddress: Address; signedXml: string; payments?: PaymentDetail[]};
  normal?: {seriesId: string; address: Address; eventId: string};
  digest?: string; handedOff: boolean; authorizedXml?: string;
}
type Doc = FiscalDocument & {cancelProtocol?: string; reviewAfter?: number; sp65?: boolean; digest?: string; protocol?: string};
type Answer = {id: string; saleId: string; digest: string; status: string; signedXml: string; protocol: string};
type Dispatch = {cancelStatus?: string; cancelProtocol?: string; canRecheck?: boolean; documentId: string; accessKey: string; authorizer: string; status: string; checkedAt: string; protocol: string; code: string};

async function load<T>(db: Db, key: string): Promise<T | null> {
  const raw = await getMeta(db, key);
  return raw ? JSON.parse(raw) as T : null;
}
export const terminal = (db: Db) => load<Setup>(db, PROFILE);
export const isSigned = (doc: FiscalDocument) => (doc as Doc).sp65 === true;
export const protectedSale = async (db: Db, id: string) => !!(await db.first('select 1 from meta where key = ?', [archive(id)]));
export const hasUnsent = async (db: Db) => !!(await db.first("select 1 from meta where key like 'sp65-doc:%' and json_extract(value,'$.handedOff')=0 limit 1"));

async function credential(db: Db, p: Profile, now: Date) {
  const cert = await load<OpenedCertificate>(db, CERTIFICATE_KEY);
  if (!cert) throw new TerminalError('Guarde o certificado A1 neste aparelho.');
  checkTerminalCertificate(cert, p.cnpj, p.fingerprint, now);
  return cert;
}

export async function prepare(db: Db, http: SyncHttp, store: string, series: string, central: string,
  address: Address, now = new Date()) {
  if (![store, series, central].every(x => v7.test(x)) || series === central) throw new TerminalError('Confira os UUIDs das séries e da loja.');
  const base = root(store);
  const p = await http.request<Profile>('GET', base + '/series/' + series + '/offline-profile');
  if (p.terminalId !== await getMeta(db, 'device_id') || p.storeId !== store || p.seriesId !== series ||
      !/^35\d{5}$/.test(p.municipality) || !Number.isInteger(p.lastNumber) || p.lastNumber < 0 || p.lastNumber > 999999999 ||
      !Number.isInteger(p.series) || p.series < 1 || p.series > 889)
    throw new TerminalError('Confira a série deste terminal e o estabelecimento de SP.');
  await credential(db, p, now);
  const config = await http.request<{series: {id: string; model: number; terminalId?: string; environment: string}[]}>('GET', base);
  if (!config.series.some(x => x.id === central && !x.terminalId && x.model === 65 && x.environment === 'homologation'))
    throw new TerminalError('Série central de homologação inválida.');
  if ([address.name, address.number, address.district, address.city].some(x => x.length < 1 || x.length > 60) ||
      !/^\d{8}$/.test(address.zip) || address.zip === '00000000') throw new TerminalError('Confira o endereço e o CEP do emitente.');
  const products = await db.all<{id: string}>('select id from product where active = 1');
  const items = new Map<string, Template>();
  let ruleRevision: number | undefined;
  for (let i = 0; i < products.length; i += 250) {
    const body = products.slice(i, i + 250).map(x => x.id);
    const batch = await http.request<{revision: number; ruleRevision?: number; date: string; items: Record<string, Template>}>(
      'POST', base + '/homologation/nfce/catalog', {body});
    ruleRevision ??= batch.ruleRevision ?? 0;
    if ((batch.ruleRevision ?? 0) !== ruleRevision || batch.date !== day(now) || batch.revision !== p.revision) throw new TerminalError('Confira o relógio e atualize o perfil fiscal.');
    for (const id of body) if (batch.items[id]) items.set(id, batch.items[id]);
  }
  if (!items.size) throw new TerminalError('Sincronize os produtos e confira as regras fiscais.');
  const setup: Setup = {profile: p, central, address: {...address, municipality: p.municipality}, date: day(now), count: items.size};
  await db.transaction(async tx => {
    await credential(tx, p, now);
    const previous = (await terminal(tx))?.profile;
    if (previous?.seriesId === series && previous.lastNumber > p.lastNumber)
      setup.profile = {...p, lastNumber: previous.lastNumber};
    await tx.run("delete from meta where key like 'sp65-item:%'");
    for (const [id, item] of items) await setMeta(tx, 'sp65-item:' + id, JSON.stringify(item));
    await setMeta(tx, PROFILE, JSON.stringify(setup));
  });
  return setup;
}

export async function queueSigned(tx: Db, engine: SyncEngine, setup: Setup, print: SalesPrint, now: Date,
  random: Random, offline: boolean, skus: string[], paid: {xml: string; details: PaymentDetail[]}) {
  const {profile: p, address} = setup;
  const {order} = print;
  const saleId = order.id;
  if (p.storeId !== order.storeId || p.terminalId !== await getMeta(tx, 'device_id') || !v7.test(saleId))
    throw new TerminalError('Confira a loja e o terminal do perfil fiscal.');
  const id = uuid7(now.getTime(), random);
  print.company = {...print.company, name: p.legalName, document: p.cnpj,
    address: [address.name, address.number, address.district, address.city, 'SP', address.zip].join(' - ')};
  if (print.customer) print.customer = {...print.customer, document: order.customerDocument, name: order.customerName ?? ''};
  const job: Job = {id, saleId, store: order.storeId, print, handedOff: false};
  const base = root(job.store);
  let path = base + '/simulation/documents';
  if (offline) {
    if (!order.cashSessionId) throw new TerminalError('Abra e sincronize o caixa deste operador antes da contingência.');
    if (setup.date !== day(now)) throw new TerminalError('Atualize o catálogo de hoje na tela do certificado.');
    const cert = await load<OpenedCertificate>(tx, CERTIFICATE_KEY);
    if (!cert) throw new TerminalError('Guarde o certificado A1 neste aparelho.');
    const total = cents(order.total);
    const general = cents(order.generalDiscountAmount);
    const sum = total + general;
    let cumulative = 0;
    let previous = 0;
    const lines: Line[] = [];
    for (const [index, item] of order.items.entries()) {
      const t = await load<Template>(tx, 'sp65-item:' + item.productId);
      if (!t || item.description !== t.name || skus[index] !== t.sku)
        throw new TerminalError('Atualize a regra e o cadastro de ' + item.description);
      const net = cents(item.total);
      cumulative += net;
      if (!Number.isSafeInteger(general * cumulative) || sum <= 0) throw new TerminalError('Valor fora do limite do PDV.');
      const target = Math.round(general * cumulative / sum);
      const share = target - previous;
      previous = target;
      const discount = cents(item.discountAmount);
      order.items[index] = {...item, unitCode: t.unit};
      lines.push({...t, quantity: String(item.quantity), price: cents(item.unitPrice), gross: net + discount, discount: discount + share});
    }
    const counter = 'sp65-number:' + p.seriesId;
    const saved = await getMeta(tx, counter);
    const archived = await tx.first<{last: number | null}>(`
      select max(json_extract(value,'$.note.number')) as last from meta
      where key glob 'sp65-doc:*' and json_extract(value,'$.note.seriesId') = ?`, [p.seriesId]);
    const floors = [p.lastNumber, Number(saved), archived?.last ?? 0];
    if ((saved !== null && !/^\d{1,9}$/.test(saved)) ||
        floors.some(n => !Number.isInteger(n) || n < 0 || n >= 999999999))
      throw new TerminalError('Confira a numeração da série.');
    const number = Math.max(...floors) + 1;
    const numericCode = randomCode(number, random);
    const issuedAt = brasiliaText(now);
    const contingency = {enteredAt: issuedAt, reason: REASON};
    const cpf = (order.customerDocument ?? '').replace(/[.\s-]/g, '');
    const {signedXml, ...qr} = signXml(p, address, cert, now, number, numericCode, contingency, cpf, lines, total, paid.xml);
    job.note = {id, saleId, seriesId: p.seriesId, terminalId: p.terminalId, revision: p.revision, number, numericCode,
      issuedAt, contingency, issuerAddress: address, signedXml, payments: paid.details};
    job.digest = digest(signedXml);
    const doc = {id, ...qr, kind: 'nfce', sp65: true, digest: job.digest, sourceId: saleId, sourceType: 'sales_order',
      sourceCode: order.code, issuedAt, createdAt: now.toISOString(), status: 'offline', series: String(p.series),
      number: String(number), environment: 'homologacao', contingency: true, messages: []};
    await keepNfce(tx, doc as unknown as FiscalDocument);
    await setMeta(tx, counter, String(number));
    path = base + '/homologation/nfce/contingencies';
  } else {
    job.payments = paid.details;
    job.normal = {seriesId: setup.central, address, eventId: uuid7(now.getTime(), random)};
  }
  await tx.run('insert into meta (key,value) values (?,?)', [archive(saleId), JSON.stringify(job)]);
  await engine.enqueue({kind: NFCE_KIND, entityId: saleId, method: 'POST', path, body: {sp65: id}}, tx);
}

function mismatch(): never { throw new TerminalError('A resposta fiscal diverge do documento no aparelho. Confira a central fiscal.'); }

export async function sendSigned(db: Db, http: SyncHttp, saleId: string, id: string): Promise<Doc> {
  const job = await load<Job>(db, archive(saleId));
  if (!job || job.id !== id || job.saleId !== saleId) mismatch();
  const base = root(job.store);
  if (job.note) {
    const doc = await keptNfce(db, saleId) as Doc | null;
    if (!doc || doc.id !== id || doc.digest !== job.digest || job.digest !== digest(job.note.signedXml) ||
        job.note.id !== id || job.note.saleId !== saleId) mismatch();
    const reply = await http.request<Answer>('POST', base + '/homologation/nfce/contingencies', {body: job.note});
    if (reply.id !== id || reply.saleId !== saleId || reply.status !== 'validated' || reply.digest !== job.digest) mismatch();
    return {...doc, status: 'pending'};
  }
  if (!job.normal) mismatch();
  const path = base + '/simulation/documents';
  const body = {id, saleId, model: '65', seriesId: job.normal.seriesId, destination: 'SP', recipient: 'consumer',
    nfe: {issuerAddress: job.normal.address, payments: job.payments}};
  const made = await http.request<Answer>('POST', path, {body});
  if (made.id !== id || made.saleId !== saleId) mismatch();
  const signed = await http.request<Answer>('POST', path + '/' + id + '/events', {body: {id: job.normal.eventId, action: 'sign'}});
  if (signed.id !== id || signed.saleId !== saleId || signed.status !== 'validated' || !/^[0-9A-F]{64}$/.test(signed.digest)) mismatch();
  const sent = await http.request<Dispatch>('POST', base + '/homologation/dispatches/' + id, {body: {}});
  if (sent.documentId !== id || sent.authorizer !== 'SP65' || !/^35\d{42}$/.test(sent.accessKey)) mismatch();
  return {id, sourceId: saleId, kind: 'nfce', sp65: true, status: 'pending', environment: 'homologacao',
    accessKey: sent.accessKey, contingency: false, messages: [], digest: signed.digest} as unknown as Doc;
}

export async function confirmSigned(tx: Db, doc: Doc) {
  const job = await load<Job>(tx, archive(doc.sourceId));
  if (!job || job.id !== doc.id || (job.note && job.digest !== doc.digest)) mismatch();
  await setMeta(tx, archive(doc.sourceId), JSON.stringify({...job, digest: doc.digest, handedOff: true}));
}

export async function refreshSigned(db: Db, http: SyncHttp, doc: Doc): Promise<Doc> {
  const job = await load<Job>(db, archive(doc.sourceId));
  if (!job || !job.handedOff || job.id !== doc.id || doc.digest !== job.digest) mismatch();
  const path = root(job.store) + '/homologation/dispatches/' + doc.id;
  const state = await http.request<Dispatch>('GET', path);
  if (state.documentId !== doc.id || state.authorizer !== 'SP65' || state.accessKey !== doc.accessKey) mismatch();
  if (doc.protocol && state.protocol && doc.protocol !== state.protocol) mismatch();
  let updated: Doc;
  if (state.status === 'pending' || state.status === 'lookup') {
    if (doc.status !== 'error') return doc;
    updated = {...doc, status: 'pending', reviewAfter: undefined, messages: []};
  } else if (state.status === 'cancelled') {
    if (state.cancelStatus !== 'cancelled' || !/^(?:\d{15}|\d{17})$/.test(state.cancelProtocol ?? '')) mismatch();
    updated = {...doc, status: 'cancelled', protocol: state.protocol || doc.protocol, cancelProtocol: state.cancelProtocol, messages: []};
  } else if (state.status === 'authorized' && ['pending', 'lookup'].includes(state.cancelStatus ?? '')) {
    updated = {...doc, status: 'cancelling', messages: []};
  } else if (state.status === 'authorized') {
    if (doc.status === 'authorized') return doc;
    const data = await http.request<Answer>('GET', path + '/receipt');
    const xml = data.signedXml;
    if (data.id !== doc.id || data.saleId !== doc.sourceId || !data.protocol || data.protocol !== state.protocol ||
        data.digest !== doc.digest || digest(xml) !== data.digest || !xml.includes('Id="NFe' + state.accessKey + '"')) mismatch();
    const qr = xml.match(/<qrCode>([^<]+)<\/qrCode>/)?.[1];
    if (!qr?.includes('?p=' + state.accessKey + '|3|2')) mismatch();
    if (!job.note) job.authorizedXml = xml;
    updated = {...doc, reviewAfter: undefined, messages: [], status: 'authorized', protocol: data.protocol, authorizedAt: state.checkedAt, qrCode: qr,
      consultUrl: xml.match(/<urlChave>([^<]+)</)?.[1] ?? null, number: String(Number(state.accessKey.slice(25, 34))),
      series: String(Number(state.accessKey.slice(22, 25)))};
  } else if (state.status === 'rejected' || state.status === 'review') {
    updated = {...doc, status: state.status === 'review' ? 'error' : 'rejected',
      reviewAfter: state.canRecheck === false ? -1 : Date.now() + 900_000,
      messages: [{code: String(state.code ?? ''), description: state.status === 'rejected'
        ? 'NFC-e rejeitada. Confira a venda na central fiscal.'
        : 'Autorização em revisão. Consulte a central fiscal antes de emitir outra nota.', correction: null}]} as Doc;
  } else mismatch();
  return db.transaction(async tx => {
    const current = await keptNfce(tx, doc.sourceId);
    if (current?.status === 'cancelled' || (current?.status === 'authorized' &&
        !['cancelled', 'cancelling'].includes(updated.status))) return current;
    await setMeta(tx, archive(doc.sourceId), JSON.stringify(job));
    await keepNfce(tx, updated);
    return updated;
  });
}

export async function signedPrint(db: Db, saleId: string) {
  const job = await load<Job>(db, archive(saleId));
  if (!job) return null;
  const doc = await keptNfce(db, saleId) as Doc | null;
  const print = job.print;
  const sale = await db.first<{json: string}>('select json from sales_order where id = ?', [saleId]);
  if (sale) {
    const updated = JSON.parse(sale.json);
    if (updated.code && !updated.provisional) print.order = {...print.order, code: updated.code, provisional: false} as typeof print.order;
  }
  if (doc && (doc.status === 'authorized' || (job.note && ['offline', 'pending'].includes(doc.status)))) {
    const xml = job.note?.signedXml ?? job.authorizedXml;
    if (!xml || doc.id !== job.id || digest(xml) !== job.digest || !doc.qrCode || !xml.includes('<qrCode>' + doc.qrCode + '</qrCode>')) mismatch();
    print.nfce = {...doc, pending: doc.status !== 'authorized'} as SalesPrint['nfce'];
  }
  return print;
}

export async function followSigned(db: Db, http: SyncHttp) {
  const pending = await db.all<{value: string}>(`select value from meta where key like 'nfce:%'
    and json_extract(value,'$.sp65')=1 and (json_extract(value,'$.status') in ('pending','cancelling') or
      (json_extract(value,'$.status')='error' and coalesce(json_extract(value,'$.reviewAfter'),0) between 0 and ?))`, [Date.now()]);
  for (const row of pending) {
    try {
      await refreshSigned(db, http, JSON.parse(row.value));
    } catch (error) {
      if (error instanceof NetworkError || (error instanceof ApiError && error.status === 401)) throw error;
      // Keep the unconfirmed document for the next sync. The sale screen also checks on demand.
    }
  }
}
