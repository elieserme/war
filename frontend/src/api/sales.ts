/**
 * Sales (02 §7, 04 §11): the types of /sales-orders, /payment-methods, /payment-terms and
 * /cash-sessions, the lists the screens choose from, and the totals computed in the browser
 * (the same rules of api/internal/sales: the server stays the source of the truth).
 */
import { useQuery } from '@tanstack/react-query';
import { useAuth } from '@/auth/auth-context';
import { STALE } from '@/providers/query-provider';
import { api } from './client';
import type { SalesPayment } from './payments';
import type { Schema } from './types';

export type SalesStatus = Schema<'SalesOrder'>['status'];
export type Channel = Schema<'SalesOrder'>['channel'];

export const SALES_STATUS: Record<SalesStatus, string> = {
  draft: 'Rascunho',
  quote: 'Orçamento',
  confirmed: 'Confirmada',
  completed: 'Concluída',
  cancelled: 'Cancelada',
  expired: 'Vencido',
};

export const CHANNELS: Record<Channel, string> = {
  counter: 'Balcão',
  pos: 'PDV',
  mobile: 'Aplicativo',
  phone: 'Telefone',
  online: 'Online',
  field: 'Externa',
  desktop: 'Desktop (balcão)',
};

/** The statuses whose order can still be changed (sales.go editable). */
export const EDITABLE: SalesStatus[] = ['draft', 'quote', 'confirmed'];

/** An item as sent (POST, PUT, /calculate); as answered it is SalesOrder['items'][number]. */
import type { SalesItem } from './sales-order';
export type { SalesItem } from './sales-order';

/** A payment as sent (complete, deliver). */
export type { SalesPayment } from './payments';

export type SalesOrder = Schema<'SalesOrder'> & Pick<import('./sales-order').SalesOrderInput, 'conditions'> & {
  schedule?: import('./payments').ScheduledDue[];
  scheduleWeights?: string[] | null;
  scheduleApplied?: boolean;
};

export type PaymentKind = Schema<'PaymentMethod'>['kind'];

export type PaymentMethod = Schema<'PaymentMethod'>;

export type PaymentTerm = Schema<'PaymentTerm'>;

export type { CashSession } from './sessions';

export type FinancialAccount = Schema<'FinancialAccount'>;

/** GET /sales-orders/{id}/print */
export type SalesPrint = Omit<Schema<'SalesPrint'>, 'order'> & { order: SalesOrder };

export type PrintParty = NonNullable<Schema<'SalesPrint'>['customer']>;

function useList<T>(resource: string, query: Record<string, string | number> = {}, enabled = true) {
  const { company } = useAuth();
  return useQuery({
    queryKey: [resource, company?.id, 'options', query],
    queryFn: ({ signal }) => api.get<T[]>(`/${resource}`, { size: 200, sort: 'sortOrder,name', active: 'true', ...query }, { signal }),
    enabled: !!company && enabled,
    staleTime: STALE.register,
  });
}

export const usePaymentMethods = (enabled = true) => useList<PaymentMethod>('payment-methods', {}, enabled);
export const usePaymentTerms = (enabled = true) => useList<PaymentTerm>('payment-terms', { sort: 'name' }, enabled);

// --- Money in cents: the browser computes like the API, without the errors of floats ---

/** '12.34' or '12,34' → 1234; '' → 0. */
export function cents(value: string | number | null | undefined): number {
  if (value === null || value === undefined || value === '') return 0;
  const number = typeof value === 'number' ? value : Number(String(value).replace(',', '.'));
  // toPrecision: 1.005 * 100 is 100.49999999999999 in floats
  return Number.isFinite(number) ? Math.round(Number((number * 100).toPrecision(15))) : 0;
}

/** 1234 → '12.34' (the decimal of the API). */
export const fromCents = (value: number): string => (value / 100).toFixed(2);

const percentOf = (amount: number, percent: number) => Math.round(Number(((amount * percent) / 100).toPrecision(15)));

export interface Totals {
  /** The gross of each item (quantity × price), its discount and its total, in cents. */
  items: { gross: number; discount: number; total: number }[];
  subtotal: number;
  /** Items' discounts + the general one. */
  discount: number;
  general: number;
  total: number;
}

/** The totals of an order as api/internal/sales computes them (calculate). */
export function computeTotals(order: {
  items: Pick<SalesItem, 'quantity' | 'unitPrice' | 'discountPercent' | 'discountAmount'>[];
  discountPercent?: string | null;
  generalDiscountAmount?: string | null;
  freightAmount?: string | null;
  otherAmount?: string | null;
}): Totals {
  let subtotal = 0;
  let itemsDiscount = 0;
  let itemsTotal = 0;
  const items = order.items.map((item) => {
    const quantity = Number(String(item.quantity ?? '0').replace(',', '.')) || 0;
    const gross = Math.round(Number((quantity * cents(item.unitPrice)).toPrecision(15)));
    const percent = Number(item.discountPercent ?? 0) || 0;
    const discount = percent > 0 ? percentOf(gross, percent) : cents(item.discountAmount);
    const total = gross - discount;
    subtotal += gross;
    itemsDiscount += discount;
    itemsTotal += total;
    return { gross, discount, total };
  });
  const percent = Number(order.discountPercent ?? 0) || 0;
  const general = percent > 0 ? percentOf(itemsTotal, percent) : cents(order.generalDiscountAmount);
  const discount = itemsDiscount + general;
  return { items, subtotal, discount, general, total: subtotal - discount + cents(order.freightAmount) + cents(order.otherAmount) };
}

/** What is still to pay, and the change of the payments in cash (received above the amount). */
export function paymentBalance(total: number, payments: Pick<SalesPayment, 'amount' | 'receivedAmount'>[]) {
  const paid = payments.reduce((sum, payment) => sum + cents(payment.amount), 0);
  const change = payments.reduce((sum, payment) => sum + (payment.receivedAmount ? Math.max(0, cents(payment.receivedAmount) - cents(payment.amount)) : 0), 0);
  return { paid, remaining: total - paid, change };
}

/** The percent of the discount over the gross (above the company's limit the approval needs sales.discount_override). */
export const discountPercentOf = (totals: Totals) => (totals.subtotal ? (totals.discount * 100) / totals.subtotal : 0);

