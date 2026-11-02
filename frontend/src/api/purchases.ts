/**
 * Compras (04 §11.5, 06 §5): purchase orders (draft → sent → partially_received/received, or
 * cancelled) and receipts (draft → confirmed, or cancelled), with the lines typed in the forms
 * and the totals computed like the API.
 */
import { decimalText, parseDecimal } from '@/shared/format';

export type PurchaseOrderStatus = 'draft' | 'sent' | 'partially_received' | 'received' | 'cancelled';
export type ReceiptStatus = 'draft' | 'confirmed' | 'cancelled';

export const ORDER_STATUS: Record<PurchaseOrderStatus, string> = {
  draft: 'Rascunho',
  sent: 'Enviado',
  partially_received: 'Recebido em parte',
  received: 'Recebido',
  cancelled: 'Cancelado',
};
export const RECEIPT_STATUS: Record<ReceiptStatus, string> = { draft: 'Rascunho', confirmed: 'Confirmado', cancelled: 'Cancelado' };

export interface PurchaseOrderItem {
  id?: string;
  line?: number;
  productId: string;
  description: string | null;
  supplierSku: string | null;
  quantity: string;
  receivedQuantity?: string;
  unitCost: string;
  discountAmount: string;
  total?: string;
}

export interface PurchaseOrder {
  id: string;
  code: string;
  supplierId: string;
  storeId: string;
  warehouseId: string | null;
  status: PurchaseOrderStatus;
  issueDate: string;
  expectedDate: string | null;
  paymentTermId: string | null;
  subtotal: string;
  discountAmount: string;
  freightAmount: string;
  otherCosts: string;
  total: string;
  notes: string | null;
  internalNotes: string | null;
  sentAt: string | null;
  cancelledAt: string | null;
  cancelReason: string | null;
  items: PurchaseOrderItem[];
}

export interface PurchaseReceiptItem {
  id?: string;
  purchaseOrderItemId: string | null;
  productId: string;
  description: string | null;
  quantity: string;
  unitCost: string;
  discountAmount: string;
  apportionedCosts?: string;
  total?: string;
  updateSalePrice: boolean;
  newSalePrice: string | null;
}

export interface PurchaseReceipt {
  id: string;
  code: string;
  purchaseOrderId: string | null;
  supplierId: string;
  warehouseId: string;
  status: ReceiptStatus;
  invoiceNumber: string | null;
  invoiceSeries: string | null;
  invoiceKey: string | null;
  invoiceDate: string | null;
  receivedAt: string | null;
  subtotal: string;
  discountAmount: string;
  freightAmount: string;
  otherCosts: string;
  total: string;
  generatePayable: boolean;
  paymentTermId: string | null;
  financialCategoryId: string | null;
  notes: string | null;
  items: PurchaseReceiptItem[];
}

/** A line typed in a form (pt-BR text). */
export interface PurchaseLine {
  key: string;
  id?: string;
  purchaseOrderItemId?: string | null;
  productId: string;
  name: string;
  quantity: string;
  unitCost: string;
  discount: string;
  /** Receipts: the new sale price of the product (empty = keep it). */
  newSalePrice: string;
  salePrice?: string | null;
}

let sequence = 0;
export const lineKey = () => `l-${Date.now()}-${++sequence}`;

/** A product picked: one more of the same line, or a new line at its cost. */
export function addLine(lines: PurchaseLine[], product: { id: string; name: string; costPrice?: string | null; salePrice?: string | null }): PurchaseLine[] {
  const index = lines.findIndex((line) => line.productId === product.id && !line.purchaseOrderItemId);
  if (index >= 0) {
    return lines.map((line, i) => (i === index ? { ...line, quantity: decimalText(String((Number(parseDecimal(line.quantity)) || 0) + 1)) } : line));
  }
  const cost = product.costPrice ? String(Number(product.costPrice)) : '';
  return [...lines, { key: lineKey(), productId: product.id, name: product.name, quantity: '1', unitCost: decimalText(cost), discount: '', newSalePrice: '', salePrice: product.salePrice ?? null }];
}

const num = (text: string) => Number(parseDecimal(text)) || 0;
/** round2 in cents, without the errors of floats. */
const toCents = (value: number) => Math.round(Number((value * 100).toPrecision(15)));

/** The totals in cents: Σ round2(quantity × cost), Σ discounts, freight and other costs. */
export function purchaseTotals(lines: PurchaseLine[], freight: string, other: string) {
  let subtotal = 0;
  let discount = 0;
  const totals = lines.map((line) => {
    const gross = toCents(num(line.quantity) * num(line.unitCost));
    const off = toCents(num(line.discount));
    subtotal += gross;
    discount += off;
    return gross - off;
  });
  const total = subtotal - discount + toCents(num(freight)) + toCents(num(other));
  return { lines: totals, subtotal, discount, total };
}

export function linesToOrderItems(lines: PurchaseLine[]) {
  return lines.map((line) => ({
    ...(line.id ? { id: line.id } : {}),
    productId: line.productId,
    quantity: parseDecimal(line.quantity) ?? '0',
    unitCost: parseDecimal(line.unitCost) ?? '0',
    discountAmount: parseDecimal(line.discount) ?? '0',
  }));
}

export function linesToReceiptItems(lines: PurchaseLine[]) {
  return linesToOrderItems(lines).map((item, index) => {
    const price = parseDecimal(lines[index].newSalePrice);
    return { ...item, purchaseOrderItemId: lines[index].purchaseOrderItemId ?? null, updateSalePrice: !!price, newSalePrice: price };
  });
}

const money = (value: string | null | undefined) => (value && Number(value) ? decimalText(String(Number(value))) : '');

export function itemsToLines(items: (PurchaseOrderItem | PurchaseReceiptItem)[]): PurchaseLine[] {
  return items.map((item) => ({
    key: item.id ?? lineKey(),
    id: item.id,
    purchaseOrderItemId: 'purchaseOrderItemId' in item ? item.purchaseOrderItemId : undefined,
    productId: item.productId,
    name: item.description ?? '',
    quantity: decimalText(String(Number(item.quantity))),
    unitCost: decimalText(String(Number(item.unitCost))),
    discount: money(item.discountAmount),
    newSalePrice: 'newSalePrice' in item && item.updateSalePrice ? money(item.newSalePrice) : '',
  }));
}

export { money as moneyText };
