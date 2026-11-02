/**
 * Sales (02 §7, 04 §11): the types of /sales-orders, /payment-methods, /payment-terms and
 * /cash-sessions, the lists the screens choose from, and the totals computed in the browser
 * (the same rules of api/internal/sales: the server stays the source of the truth).
 */
import { useQuery } from '@tanstack/react-query';
import { useAuth } from '@/auth/auth-context';
import { STALE } from '@/providers/query-provider';
import { api } from './client';

export type SalesStatus = 'draft' | 'quote' | 'confirmed' | 'completed' | 'cancelled' | 'expired';
export type Channel = 'counter' | 'pos' | 'mobile' | 'phone' | 'online' | 'field';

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
};

/** The statuses whose order can still be changed (sales.go editable). */
export const EDITABLE: SalesStatus[] = ['draft', 'quote', 'confirmed'];

export interface SalesItem {
  id?: string | null;
  line?: number;
  productId: string;
  description?: string | null;
  unitCode?: string | null;
  quantity: string;
  unitPrice?: string | null;
  discountPercent?: string | null;
  discountAmount?: string | null;
  apportionedDiscount?: string;
  total?: string;
  unitCost?: string;
  commissionPercent?: string | null;
  notes?: string | null;
}

export interface SalesPayment {
  id?: string | null;
  paymentMethodId: string;
  amount: string;
  installments: number;
  receivedAmount?: string | null;
  authorizationCode?: string | null;
  cardBrand?: string | null;
  pixTxid?: string | null;
  firstDueDate?: string | null;
  notes?: string | null;
}

export interface SalesOrder {
  id: string | null;
  number: number | null;
  code: string | null;
  channel: Channel;
  status: SalesStatus;
  customerId: string | null;
  customerName: string | null;
  customerDocument: string | null;
  storeId: string;
  warehouseId: string | null;
  sellerId: string | null;
  cashSessionId: string | null;
  serviceOrderId: string | null;
  issueDate: string | null;
  validUntil: string | null;
  deliveryDate: string | null;
  paymentTermId: string | null;
  subtotal: string;
  discountPercent: string;
  generalDiscountAmount: string;
  discountAmount: string;
  freightAmount: string;
  otherAmount: string;
  total: string;
  totalCost?: string;
  paidAmount: string;
  changeAmount: string;
  notes: string | null;
  internalNotes: string | null;
  approvedDiscountBy: string | null;
  confirmedAt: string | null;
  completedAt: string | null;
  cancelledAt: string | null;
  cancelReason: string | null;
  items: SalesItem[];
  payments: SalesPayment[];
}

export type PaymentKind = 'cash' | 'pix' | 'debit_card' | 'credit_card' | 'bank_slip' | 'bank_transfer' | 'store_credit' | 'voucher' | 'other';

export interface PaymentMethod {
  id: string;
  name: string;
  kind: PaymentKind;
  maxInstallments: number;
  generatesReceivable: boolean;
  allowsChange: boolean;
  availableInPos: boolean;
  sortOrder: number;
  active: boolean;
}

export interface PaymentTerm {
  id: string;
  name: string;
  installments: { days: number; percent: string }[];
  active: boolean;
}

export interface CashSession {
  id: string;
  storeId: string;
  financialAccountId: string;
  operatorId: string;
  status: 'open' | 'closed';
  openedAt: string;
  openingAmount: string;
  closedAt: string | null;
  closingAmountDeclared: string | null;
  closingAmountExpected: string | null;
  difference: string | null;
}

export interface FinancialAccount {
  id: string;
  name: string;
  kind: string;
  storeId: string | null;
  active: boolean;
}

/** GET /sales-orders/{id}/print */
export interface SalesPrint {
  company: PrintParty;
  store: PrintParty;
  customer: PrintParty | null;
  order: SalesOrder;
  payments: { method: string; amount: string; installments: number; receivedAmount: string | null }[];
  totalInWords: string;
}

export interface PrintParty {
  name: string;
  document: string | null;
  email: string | null;
  phone: string | null;
  address: string | null;
}

function useList<T>(resource: string, query: Record<string, string | number> = {}) {
  const { company } = useAuth();
  return useQuery({
    queryKey: [resource, company?.id, 'options', query],
    queryFn: ({ signal }) => api.get<T[]>(`/${resource}`, { size: 200, sort: 'sortOrder,name', active: 'true', ...query }, { signal }),
    enabled: !!company,
    staleTime: STALE.register,
  });
}

export const usePaymentMethods = () => useList<PaymentMethod>('payment-methods');
export const usePaymentTerms = () => useList<PaymentTerm>('payment-terms', { sort: 'name' });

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

/** The percent of the discount over the gross (the approval needs sales.discount_override above 10%). */
export const discountPercentOf = (totals: Totals) => (totals.subtotal ? (totals.discount * 100) / totals.subtotal : 0);

export const MAX_DISCOUNT_WITHOUT_APPROVAL = 10;
