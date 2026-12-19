/**
 * Compras (04 §11.5, 06 §5): purchase orders (draft → sent → partially_received/received, or
 * cancelled) and receipts (draft → confirmed, or cancelled), with the lines typed in the forms
 * and the totals computed like the API.
 */
import { decimalText, parseDecimal } from '@/shared/format';
import { type LotLine, lotLines, lotsBody } from './lots';
import type { Schema } from './types';

export type PurchaseOrderStatus = Schema<'PurchaseOrder'>['status'];
export type ReceiptStatus = Schema<'PurchaseReceipt'>['status'] | 'partially_returned' | 'returned';

export const ORDER_STATUS: Record<PurchaseOrderStatus, string> = {
  draft: 'Rascunho',
  sent: 'Enviado',
  partially_received: 'Recebido em parte',
  received: 'Recebido',
  cancelled: 'Cancelado',
};
export const RECEIPT_STATUS: Record<ReceiptStatus, string> = { draft: 'Rascunho', confirmed: 'Confirmado', partially_returned: 'Devolvido em parte', returned: 'Devolvido', cancelled: 'Cancelado' };

export type PurchaseOrderItem = Schema<'PurchaseOrderItem'>;

export type PurchaseOrder = Schema<'PurchaseOrder'>;

export type PurchaseReceiptItem = Schema<'PurchaseReceiptItem'> & { weightKg?: string | null; volumeLiters?: string | null; returnedQuantity?: string };

export type PurchaseReceipt = Schema<'PurchaseReceipt'> & { canReturnItem?: boolean; supportsCostMeasures?: boolean; insuranceAmount?: string };

/** A line typed in a form (pt-BR text). */
export interface PurchaseLine {
  measure?: string;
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
  /** Receipts of a product tracked by lot or serial: the lots that come in */
  lots?: LotLine[];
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

export type CostBasis = 'value' | 'weightKg' | 'volumeLiters';

export function positiveMeasure(value = '') {
  const clean = value.trim().replace(',', '.');
  return /^\d+([.]\d{1,4})?$/.test(clean) && Number(clean) > 0 && Number(clean) <= 99999999 ? clean : null;
}

export function linesToReceiptItems(lines: PurchaseLine[], basis: CostBasis = 'value') {
  return linesToOrderItems(lines).map((item, index) => {
    const price = parseDecimal(lines[index].newSalePrice);
    return {
      ...item,
      ...(basis === 'value' ? {} : { [basis]: positiveMeasure(lines[index].measure) }),
      purchaseOrderItemId: lines[index].purchaseOrderItemId ?? null,
      updateSalePrice: !!price,
      newSalePrice: price,
      lots: lotsBody(lines[index].lots),
    };
  });
}

const money = (value: string | null | undefined) => (value && Number(value) ? decimalText(String(Number(value))) : '');

export function itemsToLines(items: (PurchaseOrderItem | PurchaseReceiptItem)[]): PurchaseLine[] {
  return items.map((item) => ({
    measure: money((item as PurchaseReceiptItem).weightKg ?? (item as PurchaseReceiptItem).volumeLiters),
    key: item.id ?? lineKey(),
    id: item.id,
    purchaseOrderItemId: 'purchaseOrderItemId' in item ? item.purchaseOrderItemId : undefined,
    productId: item.productId,
    name: item.description ?? '',
    quantity: decimalText(String(Number(item.quantity))),
    unitCost: decimalText(String(Number(item.unitCost))),
    discount: money(item.discountAmount),
    newSalePrice: 'newSalePrice' in item && item.updateSalePrice ? money(item.newSalePrice) : '',
    lots: 'lots' in item ? lotLines(item.lots) : [],
  }));
}

export { money as moneyText };

/**
 * The import of the NF-e of the supplier (04 §7): the note read by the API (the XML, or fetched by
 * its key from the SEFAZ) with the product of the company each item matches; each item is then
 * linked to a product or marked to be registered from the note, and the import makes the draft
 * receipt (and the supplier, when new).
 */
export type NfePreview = Schema<'NfeImportPreview'>;
export type NfeItem = Schema<'NfeImportItem'>;
export type NfeImportRequest = Schema<'NfeImportRequest'>;

export const NFE_MATCH: Record<NonNullable<NfeItem['match']>, string> = {
  barcode: 'Código de barras',
  history: 'Compra anterior',
  supplier_code: 'Código do fornecedor',
};

/** A product chosen for an item. */
export interface NfeProductRef {
  id: string;
  name: string;
  sku: string;
  salePrice?: string | null;
}

/** What the user decided for an item of the note (pt-BR text in the inputs). */
export interface NfeChoice {
  /** link: an existing product (none yet when null); create: a new product from the note. */
  mode: 'link' | 'create';
  product: NfeProductRef | null;
  /** How the API found the product (shown while it is the one suggested). */
  match: NfeItem['match'];
  sku: string;
  name: string;
  unitId: string;
  salePrice: string;
  /** In the unit of the stock: the cost is the value of the item / this quantity. */
  quantity: string;
  newSalePrice: string;
}

/** The choices the preview suggests: the product found, or none (the user links or registers). */
export function initialChoices(preview: NfePreview, defaultUnitId: string | null): NfeChoice[] {
  return preview.items.map((item) => ({
    mode: 'link',
    product: item.product ? { id: item.product.id, name: item.product.name, sku: item.product.sku, salePrice: item.product.salePrice } : null,
    match: item.match,
    sku: item.code,
    name: item.description,
    unitId: item.unitId ?? defaultUnitId ?? '',
    salePrice: '',
    quantity: decimalText(String(Number(item.quantity))),
    newSalePrice: '',
  }));
}

/** An item still without a product (nor marked to be registered). */
export const unresolved = (choice: NfeChoice) => choice.mode === 'link' && !choice.product;

/** The cost of a unit for the quantity typed: the value of the item / quantity (4 places). */
export function nfeUnitCost(item: NfeItem, quantity: string): number | null {
  const q = Number(parseDecimal(quantity));
  if (!q || q <= 0) return null;
  return Math.round((Number(item.total) / q) * 10000) / 10000;
}

export interface NfeImportOptions {
  supplierId: string | null;
  warehouseId: string;
  paymentTermId: string;
  generatePayable: boolean;
}

/** The body of POST /purchase-receipts/import-nfe: each item of the note, in its order. */
export function nfeImportBody(preview: NfePreview, choices: NfeChoice[], options: NfeImportOptions): NfeImportRequest {
  const text = (value: string) => value.trim() || null;
  return {
    xml: preview.xml,
    supplierId: options.supplierId,
    warehouseId: options.warehouseId || null,
    paymentTermId: options.paymentTermId || null,
    generatePayable: options.generatePayable,
    items: preview.items.map((item, index) => {
      const choice = choices[index];
      const quantity = parseDecimal(choice.quantity);
      return {
        number: item.number,
        productId: choice.mode === 'link' ? (choice.product?.id ?? null) : null,
        newProduct:
          choice.mode === 'create'
            ? { sku: text(choice.sku), name: text(choice.name), unitId: choice.unitId || null, salePrice: parseDecimal(choice.salePrice) }
            : null,
        quantity: quantity && Number(quantity) !== Number(item.quantity) ? quantity : null,
        newSalePrice: choice.mode === 'link' ? parseDecimal(choice.newSalePrice) : null,
      };
    }),
  };
}
