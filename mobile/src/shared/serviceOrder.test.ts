import type {ServiceOrderItem, ServiceOrderPrint} from '../api/types';
import {addItem, emptyNewOrder, equipmentSummary, itemLines, itemsBody, itemTotals, newOrderBody, nextSteps} from './serviceOrder';
import {serviceOrderReceiptHtml} from './serviceOrderReceipt';

const part = {id: 'p1', name: 'Tela', kind: 'product' as const, salePrice: '150.00', promoPrice: null, promoStartsAt: null, promoEndsAt: null};
const labor = {...part, id: 's1', name: 'Mão de obra', kind: 'service' as const, salePrice: '80.00'};

test('the next steps follow the transitions of the API', () => {
  const kinds = (status: string, approvalStatus: string | null = null) =>
    nextSteps({status: status as never, approvalStatus}).map((step) => (step.kind === 'status' ? step.to : step.kind));
  expect(kinds('open')).toEqual(['diagnosing', 'in_progress']);
  expect(kinds('diagnosing')).toEqual(['awaiting_approval', 'in_progress']);
  expect(kinds('awaiting_approval')).toEqual(['approval']);
  // A rejected quote is completed with the diagnosis
  expect(kinds('awaiting_approval', 'rejected')).toEqual(['complete']);
  expect(kinds('approved')).toEqual(['in_progress']);
  expect(kinds('in_progress')).toEqual(['awaiting_parts', 'complete']);
  expect(kinds('awaiting_parts')).toEqual(['in_progress']);
  expect(kinds('completed')).toEqual(['in_progress', 'deliver']);
  expect(kinds('delivered')).toEqual([]);
  expect(kinds('cancelled')).toEqual([]);
});

test('a part added twice is one line of 2; the totals split parts and services, in cents', () => {
  let lines = addItem([], part);
  lines = addItem(lines, part);
  lines = addItem(lines, labor);
  expect(lines.map((line) => [line.name, line.quantity])).toEqual([
    ['Tela', '2'],
    ['Mão de obra', '1'],
  ]);
  lines = lines.map((line) => (line.kind === 'service' ? {...line, discount: '10,00'} : line));
  expect(itemTotals(lines)).toEqual({products: 30000, services: 7000, total: 37000});
  expect(itemsBody(lines)).toEqual([
    {productId: 'p1', quantity: '2', unitPrice: '150.00', discountAmount: '0'},
    {productId: 's1', quantity: '1', unitPrice: '80.00', discountAmount: '10.00'},
  ]);
});

test('an item of the order keeps its id when saved again', () => {
  const item = {id: 'i1', line: 1, kind: 'product', productId: 'p1', description: 'Tela', quantity: '1.000', unitPrice: '150.00', discountAmount: '0.00', total: '150.00'};
  const [line] = itemLines([item as ServiceOrderItem]);
  expect(itemsBody([line])[0]).toEqual({id: 'i1', productId: 'p1', quantity: '1', unitPrice: '150.00', discountAmount: '0'});
});

test('the new order: the empty equipments are left out and the promised day ends at 18:00', () => {
  const order = {
    ...emptyNewOrder(),
    customer: {id: 'c1', name: 'Ana'},
    contactPhone: '(11) 98888-7777',
    reportedIssue: '  Não liga  ',
  };
  order.equipments = [{...order.equipments[0], equipmentType: 'Notebook', serialNumber: 'SN1'}, {...order.equipments[0], key: 'x'}];
  const body = newOrderBody(order, 'store1', '2026-12-01');
  expect(body.customerId).toBe('c1');
  expect(body.contactPhone).toBe('11988887777');
  expect(body.reportedIssue).toBe('Não liga');
  expect(body.equipments).toEqual([
    {equipmentType: 'Notebook', brand: null, model: null, serialNumber: 'SN1', imei: null, accessories: null, condition: null, passwordHint: null},
  ]);
  expect(new Date(body.promisedAt as string).getHours()).toBe(18);
  expect(newOrderBody(order, 'store1', null).promisedAt).toBeNull();
});

test('the equipment in one line', () => {
  const equipment = {id: 'e', equipmentType: 'Celular', brand: 'Moto', model: 'G', serialNumber: null, imei: '35', accessories: null, condition: null, passwordHint: null, notes: null};
  expect(equipmentSummary({equipments: [equipment, equipment]})).toBe('Celular Moto G · IMEI 35 (+1)');
  expect(equipmentSummary({equipments: []})).toBe('');
});

test('the receipt escapes the texts and is of entry until the order is delivered', () => {
  const order = {
    code: 'OS-000001',
    status: 'open',
    priority: 'normal',
    serviceLocation: 'in_store',
    openedAt: '2026-11-20T12:00:00Z',
    promisedAt: null,
    deliveredAt: null,
    contactName: 'Ana',
    contactPhone: null,
    reportedIssue: '<b>não liga</b>',
    diagnosis: null,
    solution: null,
    equipments: [],
    items: [],
    subtotalProducts: '0',
    subtotalServices: '0',
    discountAmount: '0',
    total: '0',
    customerNotes: null,
    warrantyDays: 90,
    warrantyUntil: null,
    technicianSignatureUrl: null,
    customerSignatureUrl: null,
  };
  const data = {order, company: {name: 'Loja & Cia'}, customer: null, store: {name: 'MATRIZ', openingHours: 'Seg a sex, 8h <às> 18h'}, totalInWords: 'zero reais'} as unknown as ServiceOrderPrint;
  const html = serviceOrderReceiptHtml(data);
  expect(html).toContain('Comprovante de entrada');
  expect(html).toContain('&lt;b&gt;não liga&lt;/b&gt;');
  expect(html).toContain('Loja &amp; Cia');
  expect(html).toContain('Horário: Seg a sex, 8h &lt;às&gt; 18h');
  expect(serviceOrderReceiptHtml({...data, store: {}} as unknown as ServiceOrderPrint)).not.toContain('Horário');
  expect(serviceOrderReceiptHtml({...data, order: {...data.order, status: 'delivered'}})).toContain('Comprovante de entrega');
});
