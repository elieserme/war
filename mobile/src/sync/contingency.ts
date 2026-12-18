/**
 * The NFC-e in contingência off-line on the phone (13 §4.6, 11 §14.6, tpEmis 9), as the desktop's
 * (12 §4.5). Without the internet the phone cannot reach the ACBr API, where the certificate signs
 * the notas; so the phone may keep a copy of the certificate A1 (shared/certificate.ts) and, at a sale
 * kept on the device, numbers the nota in the series of its own (the API gives it to the device as a
 * PDV: PUT /fiscal/nfce-stations/{device}, at each sync), makes the access key and the QR code of
 * version 3 off-line (signed with the private key), shows the DANFE "emitida em contingência" and
 * puts the nota in the outbox, behind the sale: the API sends it to the ACBr API with that key and
 * that QR code when the sale arrives.
 *
 * In meta: the certificate (nfce_certificate), the PDV as the API answered (nfce_station), the next
 * number of the series used here (nfce_next:{environment}:{series}, never behind the API's), the
 * first nota without the internet (nfce_contingency_since, until the next sync) and, by sale, what
 * was printed (nfce_note:{sale}) and the document of the card until the API answers its own
 * (nfce:{sale}, status offline).
 */
import {ApiError} from '../api/errors';
import type {FiscalDocument, NfceStation, SalesPrint} from '../api/types';
import type {Db} from '../db/types';
import {getMeta, setMeta} from '../db/schema';
import {fromCents} from '../shared/format';
import {normalDocument, type CertificateInfo} from '../shared/certificate';
import type {SyncHttp} from './engine';

export const CERTIFICATE_KEY = 'nfce_certificate';
export const STATION_KEY = 'nfce_station';
export const SINCE_KEY = 'nfce_contingency_since';

/** The xJust of the notas (15 to 256 characters) */
export const REASON = 'Sem conexão com a internet no PDV';

/** The status of the document of a nota made here and not yet at the API */
export const OFFLINE = 'offline';

const nextKey = (environment: string, series: number) => `nfce_next:${environment}:${series}`;
const noteKey = (saleId: string) => `nfce_note:${saleId}`;

/** The certificate kept on the phone: the private key (PEM) and what the settings show */
interface KeptCertificate {
  der?: string;
  key: string;
  info: CertificateInfo;
}

export async function certificateInfo(db: Db): Promise<CertificateInfo | null> {
  const text = await getMeta(db, CERTIFICATE_KEY);
  return text ? (JSON.parse(text) as KeptCertificate).info : null;
}

/** The private key (PEM) kept, or null */
export async function certificateKey(db: Db): Promise<string | null> {
  const text = await getMeta(db, CERTIFICATE_KEY);
  return text ? (JSON.parse(text) as KeptCertificate).key : null;
}

/** Keeps the certificate opened and checked (shared/certificate.ts openCertificate) */
export async function keepCertificate(db: Db, certificate: KeptCertificate): Promise<void> {
  await setMeta(db, CERTIFICATE_KEY, JSON.stringify({key: certificate.key, info: certificate.info, der: certificate.der}));
}

/** Removes the certificate of the phone (the PDV stays at the API, without contingency here) */
export async function forgetCertificate(db: Db): Promise<void> {
  await db.run('delete from meta where key = ?', [CERTIFICATE_KEY]);
}

/** The PDV as the API last answered, or null */
export async function keptStation(db: Db): Promise<NfceStation | null> {
  const text = await getMeta(db, STATION_KEY);
  return text ? (JSON.parse(text) as NfceStation) : null;
}

/**
 * The phone registered (or refreshed) as a PDV at the API, when it keeps a certificate: the series,
 * the next number (never behind the one used here), the CNPJ, the state and the addresses of the QR
 * code. The phone is online, so the contingency it was in has ended. A refusal (no fiscal.issue, an
 * old server) keeps what was kept; the network error and the 401 go to the sync.
 */
export async function refreshStation(db: Db, http: SyncHttp, deviceId: string, name: string): Promise<NfceStation | null> {
  await db.run('delete from meta where key = ?', [SINCE_KEY]);
  if (await getMeta(db, 'sp65-profile')) return null;
  if (!(await getMeta(db, CERTIFICATE_KEY))) return null;
  let station: NfceStation;
  try {
    station = await http.request<NfceStation>('PUT', `/fiscal/nfce-stations/${deviceId}`, {body: {name: name.slice(0, 100)}});
  } catch (error) {
    if (error instanceof ApiError && error.status !== 401) return keptStation(db);
    throw error;
  }
  await db.transaction(async (tx) => {
    await setMeta(tx, STATION_KEY, JSON.stringify(station));
    const key = nextKey(station.environment, station.series);
    if (Number(station.nextNumber) > Number((await getMeta(tx, key)) ?? '0')) await setMeta(tx, key, String(station.nextNumber));
  });
  return station;
}

/**
 * Why the phone cannot issue an NFC-e off-line now, or null when it can: the certificate kept and
 * valid, the PDV at the API with the series and the addresses of the state.
 */
export async function unready(db: Db, now: Date): Promise<string | null> {
  const info = await certificateInfo(db);
  if (!info) return 'Guarde o certificado A1 em Configurações para emitir a NFC-e sem internet.';
  if (new Date(info.validUntil) < now) return 'O certificado A1 guardado neste aparelho venceu.';
  const station = await keptStation(db);
  if (!station) return 'O aparelho ainda não foi registrado como PDV: sincronize uma vez com o certificado guardado.';
  return station.available ? null : (station.reason ?? 'O PDV ainda não emite em contingência.');
}

/** The time of Brasília (-03:00), as the API writes the dhEmi: the month of the key and the day of the QR code */
const brasilia = (at: Date) => new Date(at.getTime() - 3 * 60 * 60 * 1000);
const pad = (n: number, size = 2) => String(n).padStart(size, '0');

/** The time in Brasília with its offset, to the second (2026-12-15T10:20:30-03:00) */
export function brasiliaText(at: Date): string {
  return `${brasilia(at).toISOString().slice(0, 19)}-03:00`;
}

/** The check digit (module 11) of the 43 first characters of an access key; a letter of the CNPJ weighs its code minus 48 */
export function keyDigit(body: string): number {
  let sum = 0;
  let weight = 2;
  for (let i = body.length - 1; i >= 0; i--) {
    sum += (body.charCodeAt(i) - 48) * weight;
    if (++weight > 9) weight = 2;
  }
  const rest = sum % 11;
  return rest > 1 ? 11 - rest : 0;
}

/** The access key (44): cUF, AAMM, CNPJ, model 65, series, number, tpEmis 9, cNF and the digit */
export function accessKey(uf: number, issued: Date, cnpj: string, series: number, number: number, code: string): string {
  const at = brasilia(issued);
  const month = `${pad(at.getUTCFullYear() % 100)}${pad(at.getUTCMonth() + 1)}`;
  const body = `${pad(uf)}${month}${normalDocument(cnpj)}65${pad(series, 3)}${pad(number, 9)}9${code}`;
  return body + keyDigit(body);
}

/**
 * The QR code of version 3 off-line (NT 2025.001): the key, the version, the environment (1 produção,
 * 2 homologação), the day of the issue, the total, the kind and the document of the consumer (empty
 * when not identified), and the signature RSA-SHA1 of all that with the certificate, in base64.
 */
export function qrCode(
  baseUrl: string,
  key: string,
  environment: string,
  issued: Date,
  totalCents: number,
  consumerDocument: string,
  sign: (text: string) => string,
): string {
  let document = normalDocument(consumerDocument);
  const kind = document.length === 14 ? '1' : document.length === 11 ? '2' : '';
  if (!kind) document = '';
  const data = [key, '3', environment === 'producao' ? '1' : '2', pad(brasilia(issued).getUTCDate()), fromCents(totalCents), kind, document].join('|');
  return `${baseUrl}?p=${data}|${sign(data)}`;
}

/** The cNF: 8 digits at random, never the number of the nota */
export function randomCode(number: number, random: (bytes: Uint8Array) => Uint8Array): string {
  for (;;) {
    const bytes = random(new Uint8Array(4));
    const value = ((bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3]) >>> 0;
    const code = value % 100_000_000;
    if (code !== number) return pad(code, 8);
  }
}

/** An NFC-e issued here without the internet: what was printed and goes to the API */
export interface ContingencyNote {
  saleId: string;
  station: string;
  series: number;
  number: number;
  code: string;
  accessKey: string;
  qrCode: string;
  consultUrl: string | null;
  environment: NfceStation['environment'];
  /** In Brasília, with the offset */
  issuedAt: string;
  enteredAt: string;
  reason: string;
  createdAt: string;
}

/** The body of POST /sales-orders/{id}/nfce */
export function contingencyBody(note: ContingencyNote) {
  return {
    contingency: {
      station: note.station,
      number: note.number,
      code: note.code,
      issuedAt: note.issuedAt,
      enteredAt: note.enteredAt,
      reason: note.reason,
      accessKey: note.accessKey,
      qrCode: note.qrCode,
    },
  };
}

export interface ContingencyIssue {
  saleId: string;
  totalCents: number;
  consumerDocument: string;
  issued: Date;
  sign: (text: string) => string;
  random: (bytes: Uint8Array) => Uint8Array;
}

/**
 * The NFC-e off-line of a sale being kept (in the transaction of the caller): the next number of the
 * series of the PDV, a cNF at random, the key, the QR code signed; the nota printed is kept here
 * (nfce_note) and the card shows it (nfce, status offline). The caller puts contingencyBody in the
 * outbox, behind the sale. Null when the phone is not ready (unready).
 */
export async function issueContingency(tx: Db, issue: ContingencyIssue): Promise<ContingencyNote | null> {
  if (await unready(tx, issue.issued)) return null;
  const station = (await keptStation(tx)) as NfceStation;
  const key = nextKey(station.environment, station.series);
  const number = Math.max(Number(station.nextNumber) || 1, Number((await getMeta(tx, key)) ?? '1') || 1);
  await setMeta(tx, key, String(number + 1));
  const code = randomCode(number, issue.random);
  // The contingency began at the first nota without the internet (until the next sync)
  const since = await getMeta(tx, SINCE_KEY);
  const entered = since && new Date(since) <= issue.issued ? new Date(since) : issue.issued;
  await setMeta(tx, SINCE_KEY, entered.toISOString());
  const issued = new Date(Math.floor(issue.issued.getTime() / 1000) * 1000);
  const accessKeyText = accessKey(station.ufCode, issued, station.cnpj, station.series, number, code);
  const note: ContingencyNote = {
    saleId: issue.saleId,
    station: station.id,
    series: station.series,
    number,
    code,
    accessKey: accessKeyText,
    qrCode: qrCode(station.qrCodeUrl ?? '', accessKeyText, station.environment, issued, issue.totalCents, issue.consumerDocument, issue.sign),
    consultUrl: station.consultUrl,
    environment: station.environment,
    issuedAt: brasiliaText(issued),
    enteredAt: brasiliaText(entered),
    reason: REASON,
    createdAt: issue.issued.toISOString(),
  };
  await setMeta(tx, noteKey(issue.saleId), JSON.stringify(note));
  const doc = {
    id: `${OFFLINE}:${issue.saleId}`,
    kind: 'nfce',
    environment: note.environment,
    sourceType: 'sales_order',
    sourceId: issue.saleId,
    sourceCode: '',
    status: OFFLINE,
    series: String(note.series),
    number: String(note.number),
    accessKey: note.accessKey,
    qrCode: note.qrCode,
    consultUrl: note.consultUrl,
    contingency: true,
    issuedAt: issued.toISOString(),
    authorizedAt: null,
    messages: [],
    createdAt: note.createdAt,
  };
  await setMeta(tx, `nfce:${issue.saleId}`, JSON.stringify(doc));
  return note;
}

/** The nota printed off-line of a sale, or null */
export async function contingencyNote(db: Db, saleId: string): Promise<ContingencyNote | null> {
  const text = await getMeta(db, noteKey(saleId));
  return text ? (JSON.parse(text) as ContingencyNote) : null;
}

/** The nota made here and not yet at the API (the card says "emitida em contingência") */
export const nfceOffline = (doc: FiscalDocument) => (doc.status as string) === OFFLINE;

/** The kind of the outbox item that asks the API to inutilize a number discarded here */
export const NFCE_DISCARD_KIND = 'nfce_discard';

/**
 * The nota of a sale that never reached the API goes with it (in the transaction of the discard);
 * the note dropped, whose number the caller asks the API to inutilize (discardItem), or null
 */
export async function dropContingency(tx: Db, saleId: string): Promise<ContingencyNote | null> {
  const note = await contingencyNote(tx, saleId);
  await tx.run('delete from meta where key = ?', [noteKey(saleId)]);
  await tx.run("delete from meta where key = ? and json_extract(value, '$.status') = ?", [`nfce:${saleId}`, OFFLINE]);
  return note;
}

/**
 * The outbox item of a number discarded: POST /fiscal/nfce-stations/{station}/discards, which
 * inutilizes it at the SEFAZ (11 §14.6). Its entity is the number in the series of the PDV, not the
 * sale (the sale is gone).
 */
export function discardItem(note: ContingencyNote) {
  return {
    kind: NFCE_DISCARD_KIND,
    entityId: `${note.station}:${note.environment}:${note.number}`,
    method: 'POST' as const,
    path: `/fiscal/nfce-stations/${note.station}/discards`,
    body: {environment: note.environment, number: note.number},
  };
}

/** The DANFE in contingency until the API's receipt has the NFC-e authorized: the nota printed here */
export type PrintNfce = NonNullable<SalesPrint['nfce']> & {issuedAt?: string | null; pending?: boolean};

export function withContingency(print: SalesPrint, note: ContingencyNote | null): SalesPrint {
  if (print.nfce || !note) return print;
  const nfce: PrintNfce = {
    accessKey: note.accessKey,
    authorizedAt: null,
    consultUrl: note.consultUrl,
    contingency: true,
    environment: note.environment,
    number: String(note.number),
    qrCode: note.qrCode,
    series: String(note.series),
    issuedAt: note.issuedAt,
    pending: true,
  };
  return {...print, nfce};
}
