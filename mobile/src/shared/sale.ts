import type { SalesOrderInput } from '../api/sales-order';
/**
 * The sale being made in the app (07 §9), as the web's sale-draft.ts: the lines, the customer and
 * the values typed (pt-BR text), the body of /sales-orders and the totals computed here (the same
 * rules of the API; POST /sales-orders/calculate confirms them).
 */
import type {Partner, PaymentMethod, Product, SalesItem, SalesPayment} from '../api/types';
import {cents, currentPrice, decimalText, fromCents, parseDecimal} from './format';
import {addLot, isTracked, lotsBody, lotsProblem, type LotLine, type Tracking} from './lots';

export interface CartLine {
  /** Local key of the line */
  key: string;
  productId: string;
  name: string;
  sku: string;
  imageThumbUrl?: string | null;
  allowFraction: boolean;
  /** pt-BR text */
  quantity: string;
  unitPrice: string;
  discountPercent: string;
  /** The tracking of the product (04 §6.3); none on a line kept before it existed */
  tracking?: Tracking;
  /** The lots or serial numbers that leave (a tracked product) */
  lots?: LotLine[];
}

export interface CartCustomer {
  id: string;
  name: string;
  document?: string | null;
}

export interface Cart {
  lines: CartLine[];
  /** null: consumidor final */
  customer: CartCustomer | null;
  /** The general discount, a percent of the items (pt-BR text) */
  discountPercent: string;
}

export const emptyCart = (): Cart => ({lines: [], customer: null, discountPercent: ''});

let sequence = 0;
const newKey = () => `line-${Date.now()}-${++sequence}`;

const numberOf = (text: string) => Number(parseDecimal(text) ?? 0) || 0;

/** Adds a product: one more in its line (without a discount), or a new line at the price of now. */
export function addProduct(
  lines: CartLine[],
  product: Pick<Product, 'id' | 'name' | 'sku' | 'imageThumbUrl' | 'allowFraction' | 'salePrice' | 'promoPrice' | 'promoStartsAt' | 'promoEndsAt'> & {
    tracking?: Tracking | null;
  },
  quantity = 1,
): CartLine[] {
  const index = lines.findIndex((line) => line.productId === product.id && !numberOf(line.discountPercent));
  if (index >= 0) {
    return lines.map((line, i) => (i === index ? {...line, quantity: decimalText(String(numberOf(line.quantity) + quantity))} : line));
  }
  return [
    ...lines,
    {
      key: newKey(),
      productId: product.id,
      name: product.name,
      sku: product.sku,
      imageThumbUrl: product.imageThumbUrl,
      allowFraction: product.allowFraction,
      quantity: decimalText(String(quantity)),
      unitPrice: decimalText(currentPrice(product).price),
      discountPercent: '',
      ...(isTracked(product.tracking) ? {tracking: product.tracking, lots: []} : {}),
    },
  ];
}

/**
 * A lot or serial number read (04 §6.3): one more of its product, with the code in the lots of the
 * line. A serial number already in the sale changes nothing.
 */
export function addProductLot(lines: CartLine[], product: Parameters<typeof addProduct>[1], code: string): CartLine[] {
  const tracking = product.tracking ?? 'none';
  const same = (line: CartLine) => line.productId === product.id;
  if (tracking === 'serial' && lines.some((line) => same(line) && line.lots?.some((lot) => lot.code.trim().toUpperCase() === code.trim().toUpperCase()))) {
    return lines;
  }
  const next = addProduct(lines, product);
  // The line that took the unit: the one without a discount (addProduct's rule)
  const index = next.findIndex((line) => same(line) && !numberOf(line.discountPercent));
  return next.map((line, i) => (i === index ? {...line, tracking, lots: addLot(line.lots, code, tracking)} : line));
}

/** One more or one less; at zero the line leaves. */
export function stepQuantity(lines: CartLine[], key: string, delta: number): CartLine[] {
  return lines.flatMap((line) => {
    if (line.key !== key) return [line];
    const next = numberOf(line.quantity) + delta;
    return next <= 0 ? [] : [{...line, quantity: decimalText(String(next))}];
  });
}

/** A quantity typed: whole numbers only when the product does not allow fractions. */
export function validQuantity(line: Pick<CartLine, 'quantity' | 'allowFraction'>): boolean {
  const value = parseDecimal(line.quantity);
  if (value === null || Number(value) <= 0) return false;
  return line.allowFraction || Number.isInteger(Number(value));
}

/** The items of the cart as the API takes them (the lots of a tracked product, when given). */
export function itemsBody(lines: CartLine[]): SalesItem[] {
  return lines.map((line) => {
    const lots = isTracked(line.tracking) ? lotsBody(line.lots, line.tracking) : [];
    return {
      productId: line.productId,
      quantity: parseDecimal(line.quantity) ?? '0',
      unitPrice: parseDecimal(line.unitPrice) ?? '0',
      discountPercent: parseDecimal(line.discountPercent) ?? '0',
      ...(lots.length ? {lots} : {}),
    };
  });
}

/**
 * The lines whose lots are not ready (none, a serial twice, or a sum other than the quantity):
 * a sale completed online needs them; the offline one may go without (13 §4.1, 04 §6.3).
 */
export const linesWithoutLots = (lines: CartLine[]) => lines.filter((line) => lotsProblem(line.tracking ?? 'none', line.quantity, line.lots) !== null);

/** The body of POST /sales-orders and of /calculate (channel mobile, 07 §9.4). */
export function cartToBody(cart: Cart, storeId: string) {
  return {
    channel: 'mobile' as const,
    storeId,
    customerId: cart.customer?.id ?? null,
    items: itemsBody(cart.lines),
    discountPercent: parseDecimal(cart.discountPercent) ?? '0',
  } satisfies SalesOrderInput;
}

export interface Totals {
  subtotal: number;
  discount: number;
  total: number;
}

const percentOf = (amount: number, percent: number) => Math.round(Number(((amount * percent) / 100).toPrecision(15)));

/** The totals in cents, as the API computes them (the web's computeTotals). */
export function cartTotals(cart: Cart): Totals {
  let subtotal = 0;
  let itemsDiscount = 0;
  let itemsTotal = 0;
  for (const item of itemsBody(cart.lines)) {
    const gross = Math.round(Number((Number(item.quantity) * cents(item.unitPrice)).toPrecision(15)));
    const discount = percentOf(gross, Number(item.discountPercent) || 0);
    subtotal += gross;
    itemsDiscount += discount;
    itemsTotal += gross - discount;
  }
  const general = percentOf(itemsTotal, numberOf(cart.discountPercent));
  const discount = itemsDiscount + general;
  return {subtotal, discount, total: subtotal - discount};
}

/** Above 10% of discount the sale needs sales.discount_override (02 §7). */
export const MAX_DISCOUNT_WITHOUT_APPROVAL = 10;
export const discountPercentOf = (totals: Totals) => (totals.subtotal ? (totals.discount * 100) / totals.subtotal : 0);

/** A payment being typed: the method, the amount, what the customer gave (cash) and the installments. */
export interface PaymentRow {
  key: string;
  method: Pick<PaymentMethod, 'id' | 'name' | 'kind' | 'allowsChange' | 'generatesReceivable' | 'maxInstallments'>;
  amount: string;
  received: string;
  installments: number;
  authorizationCode: string;
  /** LocalDate of the first installment of the crediário */
  firstDueDate: string;
}

/** The rows as the payments of the API. */
export function rowsToPayments(rows: PaymentRow[]): SalesPayment[] {
  return rows.map((row) => {
    const amount = parseDecimal(row.amount) ?? '0';
    const received = row.method.allowsChange ? parseDecimal(row.received) : null;
    return {
      paymentMethodId: row.method.id,
      amount: fromCents(cents(amount)),
      installments: Math.max(1, row.installments),
      receivedAmount: received && cents(received) > cents(amount) ? fromCents(cents(received)) : null,
      authorizationCode: row.authorizationCode.trim() || null,
      firstDueDate: row.method.generatesReceivable && row.firstDueDate ? row.firstDueDate : null,
    };
  });
}

/** What is still to pay, and the change of the payments in cash (received above the amount). */
export function paymentBalance(total: number, payments: Pick<SalesPayment, 'amount' | 'receivedAmount'>[]) {
  const paid = payments.reduce((sum, payment) => sum + cents(payment.amount), 0);
  const change = payments.reduce(
    (sum, payment) => sum + (payment.receivedAmount ? Math.max(0, cents(payment.receivedAmount) - cents(payment.amount)) : 0),
    0,
  );
  return {paid, remaining: total - paid, change};
}

/**
 * The lines of a 409 insufficient_stock (errors "items[i]": "SKU: disponível x, necessário y."),
 * by the key of the cart line.
 */
export function shortLines(errors: Record<string, string[]> | undefined, lines: CartLine[]): Record<string, string> {
  const short: Record<string, string> = {};
  for (const [field, messages] of Object.entries(errors ?? {})) {
    const match = /^items\[([0-9]+)\]/.exec(field);
    const line = match ? lines[Number(match[1])] : undefined;
    if (line) short[line.key] = messages[0] ?? '';
  }
  return short;
}

/** The customer of the sale from a partner of the list. */
export const customerOf = (partner: Pick<Partner, 'id' | 'name' | 'document'>): CartCustomer => ({
  id: partner.id,
  name: partner.name,
  document: partner.document,
});

/** The person type of a quick customer: a CNPJ (14 digits) is a company, anything else a person. */
export const personTypeOf = (document: string) => (document.replace(/[^0-9]/g, '').length === 14 ? 'company' : 'individual');
