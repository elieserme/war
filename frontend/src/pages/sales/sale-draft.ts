import type { SalesOrderInput } from '@/api/sales-order';
/**
 * The sale being made, shared by the PDV and the order editor: the items, the customer and the
 * values typed (pt-BR text), the body of /sales-orders, and the totals confirmed by
 * POST /sales-orders/calculate (06 §8.1: computed here at once, by the server 300 ms later).
 */
import { useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { api, ApiError } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { type Channel, computeTotals, type SalesItem, type SalesOrder, type Totals } from '@/api/sales';
import { decimalText, parseDecimal } from '@/shared/format';
import { type LotLine, lotLines, lotsBody } from '@/api/lots';
import type { CustomerChoice } from '@/components/erp/pickers';
import { currentPrice, type Product } from '@/pages/registry/products/product-model';

export interface DraftItem {
  /** Local key of the line (an item saved keeps its id). */
  key: string;
  id?: string | null;
  productId: string;
  variantId?: string;
  packageId?: string;
  commissionPercent?: string;
  discountAmount?: string;
  name: string;
  sku?: string;
  imageThumbUrl?: string | null;
  allowFraction?: boolean;
  /** pt-BR text. */
  quantity: string;
  unitPrice: string;
  discountPercent: string;
  notes?: string | null;
  /** Of a product tracked by lot or serial: the lots that leave */
  lots?: LotLine[];
}

export interface SaleDraft {
  paymentTermId?: string;
  deliveryDate?: string;
  hadConditions?: boolean;
  warehouseId?: string;
  issueDate?: string;
  anonymousCustomer?: { customerName?: string | null; customerDocument?: string | null };
  customer: CustomerChoice | null;
  items: DraftItem[];
  /** The general discount: an amount, or a percent of the items. */
  discountMode: 'amount' | 'percent';
  discount: string;
  freight: string;
  other: string;
  sellerId: string;
  validUntil: string;
  notes: string;
  internalNotes: string;
}

export const emptyDraft = (): SaleDraft => ({
  customer: null,
  items: [],
  discountMode: 'amount',
  discount: '',
  freight: '',
  other: '',
  sellerId: '',
  validUntil: '',
  notes: '',
  internalNotes: '',
});

let sequence = 0;
const newKey = () => `line-${Date.now()}-${++sequence}`;

/** Adds a product: one more of the same line, or a new line at its current price. */
export function addProduct(items: DraftItem[], product: Pick<Product, 'id' | 'name' | 'sku' | 'imageThumbUrl' | 'allowFraction' | 'salePrice' | 'promoPrice' | 'promoStartsAt' | 'promoEndsAt'>, quantity = 1): DraftItem[] {
  const index = items.findIndex((item) => item.productId === product.id && !item.variantId && !item.packageId && !item.lots?.length && !item.discountAmount && !Number(parseDecimal(item.discountPercent) ?? 0));
  if (index >= 0) {
    return items.map((item, i) => (i === index ? { ...item, quantity: decimalText(String(toNumber(item.quantity) + quantity)) } : item));
  }
  const { price } = currentPrice(product);
  return [
    ...items,
    {
      key: newKey(),
      productId: product.id,
      name: product.name,
      sku: product.sku,
      imageThumbUrl: product.imageThumbUrl,
      allowFraction: product.allowFraction,
      quantity: decimalText(String(quantity)),
      unitPrice: decimalText(price ?? '0'),
      discountPercent: '',
    },
  ];
}

const toNumber = (text: string) => Number(parseDecimal(text) ?? 0) || 0;

/** The items of the draft as the API takes them. */
function itemsBody(items: DraftItem[]): SalesItem[] {
  return items.map((item) => ({
    ...(item.id ? { id: item.id } : {}),
    productId: item.productId,
    ...(item.variantId && { variantId: item.variantId }),
    ...(item.packageId && { packageId: item.packageId }),
    ...(item.commissionPercent && { commissionPercent: item.commissionPercent }),
    ...(item.discountAmount && !Number(parseDecimal(item.discountPercent)) && { discountAmount: item.discountAmount }),
    quantity: parseDecimal(item.quantity) ?? '0',
    unitPrice: parseDecimal(item.unitPrice) ?? '0',
    discountPercent: parseDecimal(item.discountPercent) ?? '0',
    notes: item.notes ?? null,
    lots: lotsBody(item.lots),
  }));
}

/** The body of POST/PUT /sales-orders and of /calculate. */
export function draftToBody(draft: SaleDraft, { storeId, channel }: { storeId: string; channel: Channel }) {
  const discount = parseDecimal(draft.discount) ?? '0';
  const empty = (text: string) => (text.trim() ? text.trim() : null);
  return {
    channel,
    ...(draft.hadConditions || draft.paymentTermId || draft.deliveryDate ? {
      conditions: { paymentTermId: draft.paymentTermId || null, deliveryDate: draft.deliveryDate || null },
    } : {}),
    storeId,
    ...(draft.warehouseId && { warehouseId: draft.warehouseId }),
    ...(draft.issueDate && { issueDate: draft.issueDate }),
    ...(!draft.customer && draft.anonymousCustomer),
    customerId: draft.customer?.id ?? null,
    items: itemsBody(draft.items),
    discountPercent: draft.discountMode === 'percent' ? discount : '0',
    generalDiscountAmount: draft.discountMode === 'amount' ? discount : '0',
    freightAmount: parseDecimal(draft.freight) ?? '0',
    otherAmount: parseDecimal(draft.other) ?? '0',
    sellerId: draft.sellerId || null,
    validUntil: draft.validUntil || null,
    notes: empty(draft.notes),
    internalNotes: empty(draft.internalNotes),
  } satisfies SalesOrderInput;
}

/** An order of the API as the draft of the editor. */
export function orderToDraft(order: SalesOrder): SaleDraft {
  const percent = Number(order.discountPercent) > 0;
  const text = (value: string | null | undefined) => (value && Number(value) ? decimalText(value) : '');
  return {
    warehouseId: order.warehouseId ?? undefined,
    paymentTermId: order.conditions?.paymentTermId ?? '',
    deliveryDate: order.conditions?.deliveryDate ?? '',
    hadConditions: !!(order.conditions?.paymentTermId || order.conditions?.deliveryDate),
    issueDate: order.issueDate ?? undefined,
    anonymousCustomer: !order.customerId && (order.customerName || order.customerDocument) ?
      { customerName: order.customerName, customerDocument: order.customerDocument } : undefined,
    customer: order.customerId ? { id: order.customerId, name: order.customerName ?? '', document: order.customerDocument } : null,
    items: order.items.map((item: SalesOrder['items'][number] & {
      variantId?: string | null; packageId?: string | null; sku?: string | null; commissionPercent?: string | null;
      discountAmount?: string | null;
    }) => ({
      variantId: item.variantId ?? undefined,
      packageId: item.packageId ?? undefined,
      sku: item.sku ?? undefined,
      commissionPercent: Number(item.commissionPercent) > 0 ? item.commissionPercent! : undefined,
      discountAmount: !Number(item.discountPercent) && Number(item.discountAmount) > 0 ? item.discountAmount! : undefined,
      key: item.id ?? newKey(),
      id: item.id,
      productId: item.productId,
      name: item.description ?? '',
      quantity: decimalText(String(Number(item.quantity))),
      unitPrice: decimalText(item.unitPrice ?? '0'),
      discountPercent: text(item.discountPercent),
      notes: item.notes,
      lots: lotLines(item.lots),
    })),
    discountMode: percent ? 'percent' : 'amount',
    discount: percent ? decimalText(String(Number(order.discountPercent))) : text(order.generalDiscountAmount),
    freight: text(order.freightAmount),
    other: text(order.otherAmount),
    sellerId: order.sellerId ?? '',
    validUntil: order.validUntil ?? '',
    notes: order.notes ?? '',
    internalNotes: order.internalNotes ?? '',
  };
}

/** The totals of the draft in the browser (cents). */
export function draftTotals(draft: SaleDraft): Totals {
  const body = draftToBody(draft, { storeId: '', channel: 'counter' });
  return computeTotals(body);
}

/**
 * The totals: local at once, then the server's (POST /calculate, 300 ms after the last change).
 * The error of the server (a product inactive, a discount above the item) comes with them.
 */
export function useSaleTotals(draft: SaleDraft, storeId: string | null, channel: Channel) {
  const { company } = useAuth();
  const local = useMemo(() => draftTotals(draft), [draft]);
  const body = useMemo(() => (storeId ? draftToBody(draft, { storeId, channel }) : null), [draft, storeId, channel]);
  const [debounced, setDebounced] = useState(body);
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(body), 300);
    return () => clearTimeout(timer);
  }, [body]);

  const query = useQuery({
    queryKey: ['sales-orders', company?.id, 'calculate', debounced],
    queryFn: ({ signal }) => api.post<SalesOrder>('/sales-orders/calculate', debounced, { signal }),
    enabled: !!debounced && debounced.items.length > 0,
    retry: false,
    placeholderData: (previous) => previous,
  });
  const fresh = body === debounced && !query.isFetching && query.data && !query.isError;
  return {
    local,
    server: fresh ? query.data : undefined,
    error: query.error instanceof ApiError ? query.error : null,
    calculating: body !== debounced || query.isFetching,
  };
}
