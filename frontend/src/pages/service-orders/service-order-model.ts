/**
 * The form of a service order: the values typed (pt-BR text), the body of POST/PUT
 * /service-orders, an order back as the form, and the totals computed like the API
 * (items: quantity × price − discount; total: items − discount + other amounts).
 */
import { cents, fromCents } from '@/api/sales';
import { type AnswerDraft, answersToDraft, type Priority, type ServiceLocation, type ServiceOrder, type ServiceOrderEquipment } from '@/api/service-orders';
import { decimalText, instantInput, parseDecimal } from '@/shared/format';
import { type LotLine, lotLines, lotsBody } from '@/api/lots';
import type { CustomerChoice } from '@/components/erp/pickers';
import { currentPrice, type Product } from '@/pages/registry/products/product-model';

export interface OrderItemDraft {
  key: string;
  id?: string | null;
  productId: string;
  kind: 'product' | 'service';
  name: string;
  quantity: string;
  unitPrice: string;
  discount: string;
  /** Of a part tracked by lot or serial: the lots that leave */
  lots?: LotLine[];
}

export interface EquipmentDraft extends Required<Omit<ServiceOrderEquipment, 'id'>> {
  key: string;
  id?: string | null;
}

export interface ServiceOrderDraft {
  customer: CustomerChoice | null;
  contactName: string;
  contactPhone: string;
  priority: Priority;
  serviceLocation: ServiceLocation;
  /** datetime-local */
  promisedAt: string;
  technicianId: string;
  reportedIssue: string;
  diagnosis: string;
  customerNotes: string;
  internalNotes: string;
  equipments: EquipmentDraft[];
  items: OrderItemDraft[];
  discount: string;
  other: string;
  warrantyDays: string;
  paymentTermId: string;
  /** The questionnaire of the opening, by the id of the question */
  answers: AnswerDraft;
}

let sequence = 0;
const key = () => `k-${Date.now()}-${++sequence}`;

export const emptyEquipment = (): EquipmentDraft => ({
  key: key(),
  equipmentType: '',
  brand: '',
  model: '',
  serialNumber: '',
  imei: '',
  accessories: '',
  condition: '',
  passwordHint: '',
  notes: '',
});

/** A new order, with the warranty the company chose (company settings, 02 §11). */
export const emptyServiceOrder = (warrantyDays = 90): ServiceOrderDraft => ({
  customer: null,
  contactName: '',
  contactPhone: '',
  priority: 'normal',
  serviceLocation: 'in_store',
  promisedAt: '',
  technicianId: '',
  reportedIssue: '',
  diagnosis: '',
  customerNotes: '',
  internalNotes: '',
  equipments: [emptyEquipment()],
  items: [],
  discount: '',
  other: '',
  warrantyDays: String(warrantyDays),
  paymentTermId: '',
  answers: {},
});

/** A part or a service: one more of the same line, or a new line at the current price. */
export function addItem(items: OrderItemDraft[], product: Pick<Product, 'id' | 'name' | 'kind' | 'salePrice' | 'promoPrice' | 'promoStartsAt' | 'promoEndsAt'>): OrderItemDraft[] {
  const index = items.findIndex((item) => item.productId === product.id);
  if (index >= 0) {
    return items.map((item, i) => (i === index ? { ...item, quantity: decimalText(String((Number(parseDecimal(item.quantity)) || 0) + 1)) } : item));
  }
  return [...items, { key: key(), productId: product.id, kind: product.kind, name: product.name, quantity: '1', unitPrice: decimalText(currentPrice(product).price ?? '0'), discount: '' }];
}

const text = (value: string) => (value.trim() ? value.trim() : null);

/**
 * The body of POST/PUT /service-orders. answers (answersBody) goes when the questionnaire is
 * known; without it a PUT keeps the answers the order has.
 */
export function draftToBody(draft: ServiceOrderDraft, storeId: string, answers?: { questionId: string; answer: string }[]) {
  return {
    ...(answers ? { answers } : {}),
    customerId: draft.customer?.id ?? null,
    contactName: text(draft.contactName),
    contactPhone: draft.contactPhone.replace(/\D/g, '') || null,
    storeId,
    priority: draft.priority,
    serviceLocation: draft.serviceLocation,
    promisedAt: draft.promisedAt ? new Date(draft.promisedAt).toISOString() : null,
    technicianId: draft.technicianId || null,
    reportedIssue: draft.reportedIssue.trim(),
    diagnosis: text(draft.diagnosis),
    customerNotes: text(draft.customerNotes),
    internalNotes: text(draft.internalNotes),
    equipments: draft.equipments
      .filter((equipment) => equipment.equipmentType.trim())
      .map(({ key: _key, id, ...equipment }) => ({
        ...(id ? { id } : {}),
        ...Object.fromEntries(Object.entries(equipment).map(([name, value]) => [name, text(String(value ?? ""))])),
      })),
    items: draft.items.map((item) => ({
      ...(item.id ? { id: item.id } : {}),
      productId: item.productId,
      quantity: parseDecimal(item.quantity) ?? '0',
      unitPrice: parseDecimal(item.unitPrice) ?? '0',
      discountAmount: parseDecimal(item.discount) ?? '0',
      lots: lotsBody(item.lots),
    })),
    discountAmount: parseDecimal(draft.discount) ?? '0',
    otherAmount: parseDecimal(draft.other) ?? '0',
    warrantyDays: Number(draft.warrantyDays) || 0,
    paymentTermId: draft.paymentTermId || null,
  };
}

export function orderToDraft(order: ServiceOrder, customerName?: string): ServiceOrderDraft {
  const money = (value: string | null | undefined) => (value && Number(value) ? decimalText(value) : '');
  return {
    customer: { id: order.customerId, name: customerName ?? order.contactName ?? '', document: null },
    contactName: order.contactName ?? '',
    contactPhone: order.contactPhone ?? '',
    priority: order.priority,
    serviceLocation: order.serviceLocation,
    promisedAt: instantInput(order.promisedAt),
    technicianId: order.technicianId ?? '',
    reportedIssue: order.reportedIssue ?? '',
    diagnosis: order.diagnosis ?? '',
    customerNotes: order.customerNotes ?? '',
    internalNotes: order.internalNotes ?? '',
    equipments: order.equipments.length
      ? order.equipments.map((equipment) => ({
          ...emptyEquipment(),
          ...Object.fromEntries(Object.entries(equipment).map(([name, value]) => [name, value ?? ''])),
          key: equipment.id ?? key(),
          id: equipment.id,
        }))
      : [emptyEquipment()],
    items: order.items.map((item) => ({
      key: item.id ?? key(),
      id: item.id,
      productId: item.productId,
      kind: item.kind ?? 'product',
      name: item.description ?? '',
      quantity: decimalText(String(Number(item.quantity))),
      unitPrice: decimalText(item.unitPrice ?? '0'),
      discount: money(item.discountAmount),
      lots: lotLines(item.lots),
    })),
    discount: money(order.discountAmount),
    other: money(order.otherAmount),
    warrantyDays: String(order.warrantyDays ?? 90),
    paymentTermId: order.paymentTermId ?? '',
    answers: answersToDraft(order.answers),
  };
}

/** The totals in cents. */
export function orderTotals(draft: Pick<ServiceOrderDraft, 'items' | 'discount' | 'other'>) {
  let products = 0;
  let services = 0;
  const lines = draft.items.map((item) => {
    const quantity = Number(parseDecimal(item.quantity)) || 0;
    const total = Math.round(Number((quantity * cents(parseDecimal(item.unitPrice))).toPrecision(15))) - cents(parseDecimal(item.discount));
    if (item.kind === 'service') services += total;
    else products += total;
    return total;
  });
  const total = products + services - cents(parseDecimal(draft.discount)) + cents(parseDecimal(draft.other));
  return { lines, products, services, total, text: fromCents(total) };
}
