/**
 * The receipt of a service order as an A4 HTML page for expo-print (07 §10.2.5 and §10.4.3), from
 * GET /service-orders/{id}/print, with the layout of the web's print page: the receipt of the
 * equipment when it is left, and of the delivery once it is delivered (with the signatures). The
 * answers of the questionnaire of the opening, when there are any, follow the reported problem.
 */
import type {ServiceOrderPrint} from '../api/types';
import {formatDate, formatDateTime, formatDocument, formatMoney, formatPhone, formatQuantity, toNumber} from './format';
import {LOCATION_LABEL, PRIORITY_LABEL, STATUS_LABEL} from './serviceOrder';

const escape = (text: unknown) =>
  String(text ?? '')
    .split('&').join('&amp;')
    .split('<').join('&lt;')
    .split('>').join('&gt;')
    .split('"').join('&quot;');

type Party = {name: string; document?: string | null; address?: string | null; phone?: string | null; email?: string | null};

const documentLabel = (document: string | null | undefined) =>
  !document ? '' : document.replace(/[^0-9]/g, '').length === 11 ? `CPF ${formatDocument(document)}` : `CNPJ ${formatDocument(document)}`;

function party(p: Party): string {
  const contact = [p.phone ? formatPhone(p.phone) : '', p.email ?? ''].filter(Boolean).join(' · ');
  return [
    `<div class="bold">${escape(p.name)}</div>`,
    p.document ? `<div>${escape(documentLabel(p.document))}</div>` : '',
    p.address ? `<div>${escape(p.address)}</div>` : '',
    contact ? `<div>${escape(contact)}</div>` : '',
  ].join('');
}

const section = (title: string, body: string) => `<section><h3>${escape(title)}</h3>${body}</section>`;

const signature = (url: string | null | undefined, label: string) =>
  `<div class="signature">${url ? `<img src="${escape(url)}">` : '<div class="blank"></div>'}<div class="label">${escape(label)}</div></div>`;

/** provisional: an order kept on the device, not sent yet; its code changes when it arrives (13 §4.3) */
export function serviceOrderReceiptHtml(data: ServiceOrderPrint, provisional = false): string {
  const {order, company} = data;
  // The opening hours of the store, as typed in its register (one or more lines)
  const hours = data.store?.openingHours ? `<div style="white-space: pre-line">Horário: ${escape(data.store.openingHours)}</div>` : '';
  const customer = data.customer as Party | null;
  const delivered = order.status === 'delivered';
  const title = delivered ? 'Comprovante de entrega' : order.status === 'completed' ? 'Ordem de serviço concluída' : 'Comprovante de entrada';
  const equipments = order.equipments
    .map((e, index) =>
      section(
        `Equipamento${order.equipments.length > 1 ? ` ${index + 1}` : ''}`,
        `<div class="bold">${escape([e.equipmentType, e.brand, e.model].filter(Boolean).join(' · '))}</div>` +
          (e.serialNumber ? `<div>Série: ${escape(e.serialNumber)}</div>` : '') +
          (e.imei ? `<div>IMEI: ${escape(e.imei)}</div>` : '') +
          (e.accessories ? `<div>Acessórios: ${escape(e.accessories)}</div>` : '') +
          (e.condition ? `<div>Estado: ${escape(e.condition)}</div>` : ''),
      ),
    )
    .join('');
  const answers = order.answers ?? [];
  const questionnaire = answers.length
    ? section(
        'Questionário',
        answers.map((a) => `<div class="answer"><span class="bold">${escape(/[?:]$/.test(a.question.trim()) ? a.question.trim() : `${a.question.trim()}:`)}</span> ${escape(a.answer)}</div>`).join(''),
      )
    : '';
  const items = order.items.length
    ? `<table><thead><tr><th>Peça / serviço</th><th>Qtd.</th><th>Preço</th><th>Desconto</th><th>Total</th></tr></thead><tbody>${order.items
        .map(
          (item) =>
            `<tr><td>${escape(item.description)}</td><td class="num">${escape(formatQuantity(item.quantity))}</td><td class="num">${escape(formatMoney(item.unitPrice))}</td>` +
            `<td class="num">${toNumber(item.discountAmount) > 0 ? escape(formatMoney(item.discountAmount)) : '—'}</td><td class="num">${escape(formatMoney(item.total))}</td></tr>`,
        )
        .join('')}</tbody></table>`
    : '';
  const row = (label: string, value: string, bold = false) => `<div class="row${bold ? ' bold' : ''}"><span>${escape(label)}</span><span>${escape(value)}</span></div>`;
  const totals =
    order.items.length || toNumber(order.total) > 0
      ? `<div class="totals">${row('Peças', formatMoney(order.subtotalProducts))}${row('Serviços', formatMoney(order.subtotalServices))}${
          toNumber(order.discountAmount) > 0 ? row('Desconto', `− ${formatMoney(order.discountAmount)}`) : ''
        }${row('Total', formatMoney(order.total), true)}</div><p class="words">(${escape(data.totalInWords)})</p>`
      : '';
  const warranty = `Garantia de ${order.warrantyDays} dias${order.warrantyUntil ? `, até ${formatDate(order.warrantyUntil)},` : ' a partir da conclusão,'} sobre o serviço executado e as peças trocadas. Equipamentos não retirados em até 90 dias após o aviso de conclusão podem ser descartados conforme a lei. Apresente esta ordem na retirada.`;
  return `<!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<style>
@page { size: A4; margin: 12mm; }
body { font-family: Helvetica, Arial, sans-serif; font-size: 11px; color: #000; }
header { display: flex; justify-content: space-between; gap: 24px; border-bottom: 2px solid #000; padding-bottom: 8px; }
.right { text-align: right; } .bold { font-weight: bold; } .code { font-size: 18px; font-weight: bold; }
section { margin-top: 10px; } h3 { font-size: 11px; text-transform: uppercase; margin: 0 0 4px; border-bottom: 1px solid #999; }
table { width: 100%; border-collapse: collapse; margin-top: 10px; } th, td { border-bottom: 1px solid #ccc; padding: 3px; text-align: left; } .num { text-align: right; }
.totals { margin-left: auto; width: 45%; margin-top: 8px; } .row { display: flex; justify-content: space-between; }
.words { text-align: right; font-style: italic; } .warranty { margin-top: 14px; font-size: 10px; }
footer { display: flex; gap: 32px; margin-top: 36px; } .signature { flex: 1; text-align: center; }
.answer { margin-bottom: 2px; white-space: pre-line; }
.signature img { max-height: 60px; } .blank { height: 60px; } .label { border-top: 1px solid #000; padding-top: 2px; }
</style></head><body>
<header><div>${party(company as Party)}${hours}</div><div class="right"><div>${escape(title)}</div><div class="code">${escape(order.code)}</div>${provisional ? '<div class="bold">CÓDIGO PROVISÓRIO</div>' : ''}
<div>Abertura: ${escape(formatDateTime(order.openedAt))}</div>${order.promisedAt ? `<div>Previsão: ${escape(formatDateTime(order.promisedAt))}</div>` : ''}
${order.deliveredAt ? `<div>Entrega: ${escape(formatDateTime(order.deliveredAt))}</div>` : ''}
<div>Situação: ${escape(STATUS_LABEL[order.status])} · Prioridade: ${escape(PRIORITY_LABEL[order.priority])}</div></div></header>
${section(
  'Cliente',
  (customer ? party(customer) : `<div>${escape(order.contactName)}</div>`) +
    (order.contactPhone ? `<div>Telefone: ${escape(formatPhone(order.contactPhone))}</div>` : '') +
    `<div>Atendimento: ${escape(LOCATION_LABEL[order.serviceLocation])}</div>`,
)}
${equipments}
${section(
  'Problema relatado',
  `<div>${escape(order.reportedIssue)}</div>` +
    (order.diagnosis ? `<div class="bold">Diagnóstico</div><div>${escape(order.diagnosis)}</div>` : '') +
    (order.solution ? `<div class="bold">Solução</div><div>${escape(order.solution)}</div>` : ''),
)}
${questionnaire}
${items}${totals}
${order.customerNotes ? section('Observações', `<div>${escape(order.customerNotes)}</div>`) : ''}
<p class="warranty">${escape(warranty)}</p>
<footer>${signature(order.technicianSignatureUrl, company.name)}${signature(order.customerSignatureUrl, customer?.name ?? order.contactName ?? 'Cliente')}</footer>
</body></html>`;
}
