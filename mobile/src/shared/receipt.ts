/**
 * The receipt of a sale or a quote as an HTML page for expo-print (07 §9.5), from GET
 * /sales-orders/{id}/print: the layout of the web's 80 mm receipt (sale-print-page.tsx). Not a
 * fiscal document, unless the sale has its NFC-e authorized (print.nfce, 11 §14): then it is the
 * DANFE NFC-e, with the consultation by the key and the QR code (saleReceiptHtml makes its SVG).
 */
import QRCode from 'qrcode';

import type {SalesPrint} from '../api/types';
import {formatDate, formatDateTime, formatMoney, formatPhone, formatQuantity, toNumber} from './format';
import {documentLabel, escapeHtml as escape} from './html';

const row = (label: string, value: string, bold = false) =>
  `<div class="row${bold ? ' bold' : ''}"><span>${escape(label)}</span><span>${escape(value)}</span></div>`;

/** The key of access in groups of 4, as the DANFE prints it */
export const keyGroups = (key: string) => key.replace(/(.{4})/g, '$1 ').trim();

/** The block of the NFC-e at the end of the DANFE NFC-e: the consultation, the key, the consumer, the number and the QR */
function nfceBlock(data: SalesPrint, qrSvg: string): string {
  const nfce = data.nfce;
  if (!nfce) return '';
  const line = '<div class="line"></div>';
  const homologation =
    nfce.environment !== 'producao' ? `${line}<div class="center bold">EMITIDA EM AMBIENTE DE HOMOLOGAÇÃO<br>SEM VALOR FISCAL</div>` : '';
  const extra = nfce as {issuedAt?: string | null; pending?: boolean; protocol?: string};
  const contingency = nfce.contingency
    ? `${line}<div class="center bold">EMITIDA EM CONTINGÊNCIA${extra.pending ? '<br>Pendente de autorização' : ''}</div>`
    : '';
  const consumer = data.customer?.document
    ? `CONSUMIDOR ${escape(documentLabel(data.customer.document))}${data.customer.name ? ` ${escape(data.customer.name)}` : ''}`
    : 'CONSUMIDOR NÃO IDENTIFICADO';
  return `${homologation}${contingency}${line}
<div class="center">Consulte pela Chave de Acesso em</div>
${nfce.consultUrl ? `<div class="center wrap">${escape(nfce.consultUrl)}</div>` : ''}
<div class="center">${escape(keyGroups(nfce.accessKey ?? ''))}</div>
${line}<div class="center">${consumer}</div>
<div class="center bold">NFC-e nº ${escape(nfce.number ?? '')} Série ${escape(nfce.series ?? '')} ${escape(formatDateTime(nfce.authorizedAt ?? extra.issuedAt ?? ''))}</div>
${extra.protocol ? '<div class="center">Protocolo ' + escape(extra.protocol) + '</div>' : ''}
${qrSvg ? `<div class="qr">${qrSvg}</div>` : ''}`;
}

/** The receipt with the SVG of the QR code of the NFC-e, when the sale has one */
export async function saleReceiptHtml(data: SalesPrint, provisional = false): Promise<string> {
  const qr = data.nfce?.qrCode ? await QRCode.toString(data.nfce.qrCode, {type: 'svg', errorCorrectionLevel: 'M', margin: 2}) : '';
  return receiptHtml(data, provisional, qr);
}

/** provisional: a sale kept on the device, not sent yet; its code changes when it arrives (13 §4.1) */
export function receiptHtml(data: SalesPrint, provisional = false, qrSvg = ''): string {
  const {order, company} = data;
  const nfce = !!data.nfce;
  const quote = order.status === 'quote';
  const items = order.items
    .map(
      (item) =>
        `<div class="item"><div>${item.line} ${escape(item.description)}</div>` +
        row(
          `${formatQuantity(item.quantity)} ${item.unitCode ?? ''} x ${formatMoney(item.unitPrice)}${toNumber(item.discountAmount) > 0 ? ` -${formatMoney(item.discountAmount)}` : ''}`,
          formatMoney(item.total),
        ) +
        '</div>',
    )
    .join('');
  const plan = !nfce && order.scheduleApplied && order.schedule?.length
    ? row('Parcelamento confirmado', order.schedule[0].name, true) +
      order.schedule.map((part, i) => row(`${i + 1}ª · ${formatDate(part.dueDate)}`, formatMoney(part.amount))).join('')
    : '';
  const payments = data.payments
    .map(
      (payment) =>
        row(payment.installments > 1 ? `${payment.method} ${payment.installments}x` : payment.method, formatMoney(payment.amount)) +
        (payment.receivedAmount ? row('  Recebido', formatMoney(payment.receivedAmount)) : ''),
    )
    .join('');
  const line = '<div class="line"></div>';
  const contact = [company.phone ? formatPhone(company.phone) : '', company.email ?? ''].filter(Boolean).join(' · ');
  return `<!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<style>
@page { size: 80mm auto; margin: 4mm; }
body { font-family: monospace; font-size: 11px; line-height: 1.35; color: #000; width: 72mm; margin: 0 auto; }
.center { text-align: center; } .bold { font-weight: bold; } .total { font-size: 13px; }
.row { display: flex; justify-content: space-between; gap: 8px; }
.line { border-top: 1px dashed #000; margin: 6px 0; } .item { margin-bottom: 4px; }
.wrap { word-break: break-all; } .qr { width: 35mm; margin: 6px auto 0; } .qr svg { width: 100%; height: auto; display: block; }
</style></head><body>
<div class="center"><div class="bold">${escape(company.name)}</div>
${company.document ? `<div>${escape(documentLabel(company.document))}</div>` : ''}
${company.address ? `<div>${escape(company.address)}</div>` : ''}
${contact ? `<div>${escape(contact)}</div>` : ''}
${data.store.name ? `<div>Loja: ${escape(data.store.name)}</div>` : ''}
${data.store.openingHours ? `<div style="white-space: pre-line">Horário: ${escape(data.store.openingHours)}</div>` : ''}</div>
${line}
${nfce ? '<div class="center bold">DANFE NFC-e</div><div class="center">Documento Auxiliar da Nota Fiscal de Consumidor Eletrônica</div>' + line : ''}
<div class="center bold">${quote ? 'ORÇAMENTO' : nfce ? 'VENDA' : 'COMPROVANTE DE VENDA'} ${escape(order.code)}</div>
${provisional ? '<div class="center bold">CÓDIGO PROVISÓRIO</div>' : ''}
${nfce ? '' : '<div class="center">Não é documento fiscal</div>'}
<div class="center">${escape(formatDateTime(order.completedAt ?? order.confirmedAt ?? order.issueDate))}</div>
${quote && order.validUntil ? `<div class="center">Válido até ${escape(order.validUntil.split('-').reverse().join('/'))}</div>` : ''}
${line}${items}${line}
${row('Subtotal', formatMoney(order.subtotal))}
${toNumber(order.discountAmount) > 0 ? row('Descontos', `-${formatMoney(order.discountAmount)}`) : ''}
${toNumber(order.freightAmount) > 0 ? row('Frete', formatMoney(order.freightAmount)) : ''}
${toNumber(order.otherAmount) > 0 ? row('Outros', formatMoney(order.otherAmount)) : ''}
<div class="row bold total"><span>TOTAL</span><span>${escape(formatMoney(order.total))}</span></div>
<div class="center">(${escape(data.totalInWords)})</div>
${payments ? line + payments : ''}
${plan ? line + plan : ''}
${toNumber(order.changeAmount) > 0 ? row('Troco', formatMoney(order.changeAmount)) : ''}
${!nfce && data.customer ? `${line}<div>Cliente: ${escape(data.customer.name)}</div>${data.customer.document ? `<div>${escape(documentLabel(data.customer.document))}</div>` : ''}` : ''}
${nfceBlock(data, qrSvg)}
</body></html>`;
}
