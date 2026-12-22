/** Fixed subset of Decisao.Nfce/NFe for SP retail contingency in homologation. */
import forge from 'node-forge';
import {signer, checkTerminalCertificate, type OpenedCertificate} from '../shared/certificate';
import type {PaymentMethod, SalesPayment} from '../api/types';
import {cents, fromCents} from '../shared/format';
import {accessKey, brasiliaText, qrCode} from './contingency';

export class TerminalError extends Error {}

export type Address = {name: string; number: string; district: string; city: string; municipality: string; zip: string};
export interface Profile {
  storeId: string; seriesId: string; terminalId: string; series: number; lastNumber: number;
  cnpj: string; legalName: string; regime: string; stateRegistration: string; municipality: string;
  revision: number; fingerprint: string;
}
export interface Template {
  name: string; sku: string; unit: string; barcode: string | null; ncm: string; cest: string | null;
  origin: number; cfop: string; csosn: string; pis: string; cofins: string;
}
export interface Line extends Template {
  quantity: string; price: number; gross: number; discount: number; // amounts in cents
}
export const digest = (text: string) => forge.md.sha256.create().update(text, 'utf8').digest().toHex().toUpperCase();
const namespace = 'http://www.portalfiscal.inf.br/nfe';
const ds = 'http://www.w3.org/2000/09/xmldsig#';
const c14n = 'http://www.w3.org/TR/2001/REC-xml-c14n-20010315';
const portal = 'https://www.homologacao.nfce.fazenda.sp.gov.br/';
function text(value: string | number) {
  if (value == null) throw new TerminalError('Campo fiscal obrigatório ausente.');
  const s = String(value);
  if (!s.trim() || s !== s.trim() || /[\p{Cc}]/u.test(s)) throw new TerminalError('Texto fiscal inválido.');
  return s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}
const fields = (obj: Record<string, string | number>) =>
  Object.entries(obj).map(([k, v]) => '<' + k + '>' + text(v) + '</' + k + '>').join('');

function detail(x: Line, i: number) {
  if (!['102', '103', '300', '400'].includes(x.csosn) || !/^0[4-9]$/.test(x.pis) || !/^0[4-9]$/.test(x.cofins) ||
      !/^5\d{3}$/.test(x.cfop) || !/^\d{8}$/.test(x.ncm) || (x.cest && !/^\d{7}$/.test(x.cest)) ||
      x.sku.length > 60 || x.unit.length > 6 || x.name.length > 120 || !/^\d+\.\d{4}$/.test(x.quantity) ||
      x.price <= 0 || x.gross <= 0 || x.discount < 0 || x.discount > x.gross) throw new TerminalError('Item fiscal incompatível: ' + x.name);
  const gtin = x.barcode?.trim() || 'SEM GTIN';
  if (gtin !== 'SEM GTIN' && !/^(?:\d{8}|\d{12,14})$/.test(gtin)) throw new TerminalError('GTIN inválido: ' + x.name);
  const price = fromCents(x.price) + '00';
  const prod = fields({cProd: x.sku, cEAN: gtin,
    xProd: i ? x.name : 'NOTA FISCAL EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL',
    NCM: x.ncm, ...(x.cest ? {CEST: x.cest} : {}), CFOP: x.cfop, uCom: x.unit, qCom: x.quantity, vUnCom: price,
    vProd: fromCents(x.gross), cEANTrib: gtin, uTrib: x.unit, qTrib: x.quantity, vUnTrib: price,
    ...(x.discount ? {vDesc: fromCents(x.discount)} : {}), indTot: 1});
  return '<det nItem="' + (i + 1) + '"><prod>' + prod + '</prod><imposto><ICMS><ICMSSN102>' +
    fields({orig: x.origin, CSOSN: x.csosn}) + '</ICMSSN102></ICMS><PIS><PISNT>' + fields({CST: x.pis}) +
    '</PISNT></PIS><COFINS><COFINSNT>' + fields({CST: x.cofins}) + '</COFINSNT></COFINS></imposto></det>';
}

// Only the fixed empty algorithm elements and the two root attribute lists need canonicalization.
// All variable content above is escaped character data, never a fragment supplied by the caller.
function signature(id: string, content: string, der: string, sign: (s: string) => string) {
  const canonical = '<infNFe xmlns="' + namespace + '" Id="' + id + '" versao="4.00">' + content + '</infNFe>';
  const hash = forge.util.encode64(forge.md.sha1.create().update(canonical, 'utf8').digest().getBytes());
  const algorithm = (name: string, uri: string) => '<' + name + ' Algorithm="' + uri + '" />';
  const info = algorithm('CanonicalizationMethod', c14n) + algorithm('SignatureMethod', ds + 'rsa-sha1') +
    '<Reference URI="#' + id + '"><Transforms>' + algorithm('Transform', ds + 'enveloped-signature') +
    algorithm('Transform', c14n) + '</Transforms>' + algorithm('DigestMethod', ds + 'sha1') +
    fields({DigestValue: hash}) + '</Reference>';
  const expanded = info.replace(/<(\w+) Algorithm="([^"]+)" \/>/g, '<$1 Algorithm="$2"></$1>');
  const value = sign('<SignedInfo xmlns="' + ds + '">' + expanded + '</SignedInfo>');
  return '<Signature xmlns="' + ds + '"><SignedInfo>' + info + '</SignedInfo>' + fields({SignatureValue: value}) +
    '<KeyInfo><X509Data>' + fields({X509Certificate: der}) + '</X509Data></KeyInfo></Signature>';
}

function validCpf(cpf: string) {
  if (!/^\d{11}$/.test(cpf) || /^(\d)\1+$/.test(cpf)) return false;
  return [9, 10].every(n => {
    const sum = [...cpf.slice(0, n)].reduce((a, c, i) => a + Number(c) * (n + 1 - i), 0);
    return ((sum * 10) % 11) % 10 === Number(cpf[n]);
  });
}

export type PaymentDetail = {paymentId: string; pixType?: 'static'; integration?: 2};

export function settlement(payments: SalesPayment[], methods: PaymentMethod[], total: number) {
  const details: PaymentDetail[] = [];
  const ids = new Set<string>();
  let net = 0, change = 0;
  if (!payments.length || payments.length > 50) throw new TerminalError('Confira os pagamentos da NFC-e.');
  const rows = payments.map(p => {
    const method = methods.find(m => m.id === p.paymentMethodId);
    const amount = cents(p.amount), received = p.receivedAmount == null ? amount : cents(p.receivedAmount);
    const count = p.installments ?? 1;
    const deferred = method?.kind === 'store_credit' || method?.kind === 'bank_slip';
    if (!method || !p.id || !/^[\da-f]{8}-[\da-f]{4}-7[\da-f]{3}-[89ab][\da-f]{3}-[\da-f]{12}$/.test(p.id) || ids.has(p.id) || !Number.isSafeInteger(amount) || !Number.isSafeInteger(received) ||
        !Number.isInteger(count) || count < 1 || count > (method.maxInstallments ?? 1) || amount < count ||
        (count > 1 && method.kind !== 'credit_card' && !deferred) || received < amount ||
        (received > amount && (method.kind !== 'cash' || !method.allowsChange)))
      throw new TerminalError('Confira o pagamento, as parcelas e o troco da NFC-e.');
    ids.add(p.id);
    let code: string;
    let card = '';
    switch (method.kind) {
      case 'store_credit':
      case 'bank_slip':
        if (p.schedule?.length !== count || p.pixTxid != null || p.cardBrand != null || p.authorizationCode != null)
          throw new TerminalError('Confira o parcelamento da NFC-e.');
        code = method.kind === 'store_credit' ? '05' : '15';
        break;
      case 'cash': code = '01'; break;
      case 'pix':
        if (p.pixTxid) throw new TerminalError('Use Pix estático na NFC-e deste PDV.');
        code = '20';
        details.push({paymentId: p.id, pixType: 'static'});
        break;
      case 'credit_card':
      case 'debit_card':
        code = method.kind === 'credit_card' ? '03' : '04';
        if ((p.cardBrand != null && !/^\d{2}$/.test(p.cardBrand)) ||
            (p.authorizationCode != null && (!p.authorizationCode || p.authorizationCode.length > 128)))
          throw new TerminalError('Confira a bandeira e a autorização do cartão.');
        details.push({paymentId: p.id, integration: 2});
        card = '<card>' + fields({tpIntegra: 2}) + (p.cardBrand ? fields({tBand: p.cardBrand}) : '') +
          (p.authorizationCode ? fields({cAut: p.authorizationCode}) : '') + '</card>';
        break;
      default: throw new TerminalError('Forma de pagamento incompatível com a NFC-e.');
    }
    net += amount;
    change += received - amount;
    return '<detPag>' + fields({indPag: deferred || count > 1 ? 1 : 0, tPag: code, vPag: fromCents(received)}) + card + '</detPag>';
  });
  if (net !== total || !Number.isSafeInteger(change)) throw new TerminalError('Pagamentos divergentes da venda.');
  const xml = '<pag>' + rows.join('') + (change ? fields({vTroco: fromCents(change)}) : '') + '</pag>';
  return {xml, details};
}

export function signXml(p: Profile, a: Address, cert: OpenedCertificate, issued: Date, number: number, code: string,
  contingency: {enteredAt: string; reason: string}, cpf: string, lines: Line[], total: number, paymentXml: string) {
  const der = checkTerminalCertificate(cert, p.cnpj, p.fingerprint, issued);
  const sign = signer(cert.key);
  const gross = lines.reduce((s, l) => s + l.gross, 0);
  const discount = lines.reduce((s, l) => s + l.discount, 0);
  if (gross - discount !== total || total <= 0 || !Number.isSafeInteger(gross) || !lines.length || lines.length > 500 ||
      (cpf && !validCpf(cpf)) || !/^35\d{5}$/.test(p.municipality) || p.municipality !== a.municipality ||
      !/^\d{14}$/.test(p.cnpj) || !['mei', 'simples_nacional'].includes(p.regime) ||
      number < 1 || number > 999999999 || !/^\d{8}$/.test(code) || Number(code) === number)
    throw new TerminalError('Confira os dados fiscais, o CPF e os totais da NFC-e.');
  const key = accessKey(35, issued, p.cnpj, p.series, number, code);
  const id = 'NFe' + key;
  const ide = fields({cUF: 35, cNF: code, natOp: 'VENDA', mod: 65, serie: p.series, nNF: number,
    dhEmi: brasiliaText(issued), tpNF: 1, idDest: 1, cMunFG: p.municipality, tpImp: 4, tpEmis: 9,
    cDV: key[43], tpAmb: 2, finNFe: 1, indFinal: 1, indPres: 1, procEmi: 0, verProc: 'Decisao-1',
    dhCont: brasiliaText(new Date(contingency.enteredAt)), xJust: contingency.reason});
  const emit = fields({CNPJ: p.cnpj, xNome: p.legalName}) + '<enderEmit>' +
    fields({xLgr: a.name, nro: a.number, xBairro: a.district, cMun: a.municipality, xMun: a.city,
      UF: 'SP', CEP: a.zip, cPais: 1058, xPais: 'BRASIL'}) + '</enderEmit>' +
    fields({IE: p.stateRegistration, CRT: p.regime === 'mei' ? 4 : 1});
  const dest = cpf ? '<dest>' + fields({CPF: cpf, xNome: 'NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL', indIEDest: 9}) + '</dest>' : '';
  const zero = '0.00';
  const totals = fields({vBC: zero, vICMS: zero, vICMSDeson: zero, vFCP: zero, vBCST: zero, vST: zero,
    vFCPST: zero, vFCPSTRet: zero, vProd: fromCents(gross), vFrete: zero, vSeg: zero, vDesc: fromCents(discount),
    vII: zero, vIPI: zero, vIPIDevol: zero, vPIS: zero, vCOFINS: zero, vOutro: zero, vNF: fromCents(total)});
  const content = '<ide>' + ide + '</ide><emit>' + emit + '</emit>' + dest + lines.map(detail).join('') +
    '<total><ICMSTot>' + totals + '</ICMSTot></total><transp><modFrete>9</modFrete></transp>' + paymentXml;
  const qr = qrCode(portal + 'qrcode', key, 'homologacao', issued, total, cpf, sign);
  const consultUrl = portal + 'consulta';
  const signedXml = '<NFe xmlns="' + namespace + '"><infNFe versao="4.00" Id="' + id + '">' + content +
    '</infNFe><infNFeSupl>' + fields({qrCode: qr, urlChave: consultUrl}) + '</infNFeSupl>' + signature(id, content, der, sign) + '</NFe>';
  if (signedXml.length > 1_000_000) throw new TerminalError('XML da NFC-e acima do limite.');
  return {signedXml, accessKey: key, qrCode: qr, consultUrl};
}
