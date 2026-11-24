/**
 * The receipt of a sale or a quote as an HTML page for expo-print (07 §9.5), from GET
 * /sales-orders/{id}/print: the layout of the web's 80 mm receipt (sale-print-page.tsx). Not a
 * fiscal document.
 */
import type {SalesPrint} from '../api/types';
import {formatDateTime, formatDocument, formatMoney, formatPhone, formatQuantity, toNumber} from './format';

const escape = (text: unknown) =>
  String(text ?? '')
    .split('&').join('&amp;')
    .split('<').join('&lt;')
    .split('>').join('&gt;')
    .split('"').join('&quot;');

const documentLabel = (document: string | null | undefined) =>
  !document ? '' : document.replace(/[^0-9]/g, '').length === 11 ? `CPF ${formatDocument(document)}` : `CNPJ ${formatDocument(document)}`;

const row = (label: string, value: string, bold = false) =>
  `<div class="row${bold ? ' bold' : ''}"><span>${escape(label)}</span><span>${escape(value)}</span></div>`;

/** provisional: a sale kept on the device, not sent yet; its code changes when it arrives (13 §4.1) */
export function receiptHtml(data: SalesPrint, provisional = false): string {
  const {order, company} = data;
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
</style></head><body>
<div class="center"><div class="bold">${escape(company.name)}</div>
${company.document ? `<div>${escape(documentLabel(company.document))}</div>` : ''}
${company.address ? `<div>${escape(company.address)}</div>` : ''}
${contact ? `<div>${escape(contact)}</div>` : ''}
${data.store.name ? `<div>Loja: ${escape(data.store.name)}</div>` : ''}
${data.store.openingHours ? `<div style="white-space: pre-line">Horário: ${escape(data.store.openingHours)}</div>` : ''}</div>
${line}
<div class="center bold">${quote ? 'ORÇAMENTO' : 'COMPROVANTE DE VENDA'} ${escape(order.code)}</div>
${provisional ? '<div class="center bold">CÓDIGO PROVISÓRIO</div>' : ''}
<div class="center">Não é documento fiscal</div>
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
${toNumber(order.changeAmount) > 0 ? row('Troco', formatMoney(order.changeAmount)) : ''}
${data.customer ? `${line}<div>Cliente: ${escape(data.customer.name)}</div>${data.customer.document ? `<div>${escape(documentLabel(data.customer.document))}</div>` : ''}` : ''}
</body></html>`;
}
