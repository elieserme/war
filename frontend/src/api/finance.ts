/**
 * Financeiro (04 §11.5–11.6, 06 §5): titles (receivable/payable) and their installments, the
 * settlements, the accounts and their statements, the manual entries, the transfers between
 * accounts and the cash sessions. The labels mirror api/internal/util/enums.go.
 */
import { useQuery } from '@tanstack/react-query';
import { useAuth } from '@/auth/auth-context';
import { STALE } from '@/providers/query-provider';
import { decimalText, parseDecimal, toNumber } from '@/shared/format';
import { api } from './client';
import { usePartnerNames } from './stock';
import type { Schema } from './types';

export type TitleKind = Schema<'FinancialTitle'>['kind'];
export type TitleStatus = Schema<'FinancialTitle'>['status'] | 'credited';
export type Direction = Schema<'FinancialTransaction'>['direction'];

type WithCreditStatus<T> = Omit<T, 'status'> & { readonly status: TitleStatus };
export type TitleInstallment = WithCreditStatus<Schema<'FinancialTitleInstallment'>>;

type CreditBalance = { creditedAmount?: string; remaining?: string };
export type FinancialTitle = WithCreditStatus<Omit<Schema<'FinancialTitle'>, 'installments'>> & CreditBalance & {
  storeId?: string | null;
  originalReceiptId?: string | null;
  installments: (TitleInstallment & CreditBalance)[];
};

export function outstanding(total: string, paid: string | null | undefined, balance: CreditBalance) {
  if (balance.remaining != null) return toNumber(balance.remaining);
  return Math.max(0, Math.round((toNumber(total) - toNumber(paid) - toNumber(balance.creditedAmount)) * 100) / 100);
}

export type InstallmentView = WithCreditStatus<Schema<'FinancialInstallmentView'>> & CreditBalance & { storeId?: string | null };

export type Account = Schema<'FinancialAccount'>;

export type Transaction = Schema<'FinancialTransaction'> & { saleId?: string | null; cashSessionId?: string | null };

export interface CashMovement {
  id: string;
  operationId: string;
  accountId: string;
  cashSessionId: string;
  saleId: string | null;
  transactionDate: string;
  direction: 'credit' | 'debit';
  amount: string;
  kind: string;
  description: string;
}

export type Statement = Omit<Schema<'Statement'>, 'transactions'> & { transactions: (Transaction & { paymentMethodName?: string | null })[]; openingAdjustment?: string; reversedTransactionIds?: string[] };

export type Category = Schema<'FinancialCategory'>;

export type Transfer = Schema<'FinancialTransfer'>;

export type MethodTotal = Schema<'MethodTotal'>;

export type { CashSession as CashSessionView, CashSummary } from './sessions';

export const TITLE_KIND: Record<TitleKind, string> = { receivable: 'A receber', payable: 'A pagar' };
export const TITLE_STATUS: Record<TitleStatus, string> = { open: 'Em aberto', credited: 'Abatido', partial: 'Parcial', paid: 'Pago', cancelled: 'Cancelado' };
export const INSTALLMENT_STATUS: Record<TitleStatus, string> = { open: 'Em aberto', credited: 'Abatida', partial: 'Parcial', paid: 'Paga', cancelled: 'Cancelada' };
export const TRANSACTION_KIND: Record<string, string> = {
  settlement: 'Baixa',
  sale_return: 'Devolução de venda',
  manual: 'Lançamento avulso',
  transfer: 'Transferência',
  cash_opening: 'Abertura de caixa',
  cash_withdrawal: 'Sangria',
  cash_supply: 'Suprimento',
  cash_closing_adjustment: 'Diferença de caixa',
  fee: 'Taxa',
  reversal: 'Estorno',
};

/** The kinds the API does not reverse by /reverse (the cash ones and transfers). */
const NOT_REVERSIBLE = ['sale_return', 'transfer', 'cash_opening', 'cash_withdrawal', 'cash_supply', 'cash_closing_adjustment', 'reversal'];
export const reversibleTransaction = (transaction: Pick<Transaction, 'kind' | 'reversedAt'> & Partial<Pick<Transaction, 'saleId' | 'cashSessionId'>>) => !transaction.saleId && !transaction.cashSessionId && !NOT_REVERSIBLE.includes(transaction.kind) && !transaction.reversedAt;

/** The page of the document behind a title. */
export function titleSource(title: Pick<FinancialTitle, 'sourceType' | 'sourceId' | 'originalReceiptId'>): { to: string; label: string } | null {
  if (title.originalReceiptId) return { to: `/purchasing/receipts/${title.originalReceiptId}`, label: 'Devolução de compra' };
  if (title.sourceType === 'purchase_return' && title.sourceId) return { to: `/purchasing/receipts/${title.sourceId}`, label: 'Devolução de compra' };
  if (!title.sourceId) return null;
  if (title.sourceType === 'sales_order') return { to: `/sales/orders/${title.sourceId}`, label: 'Venda' };
  if (title.sourceType === 'service_order') return { to: `/service-orders/${title.sourceId}`, label: 'Ordem de serviço' };
  if (title.sourceType === 'purchase_receipt') return { to: `/purchasing/receipts/${title.sourceId}`, label: 'Recebimento de compra' };
  return null;
}

/** What is paid on a settlement: amount + interest + fine − discount (cents). */
export function settlementTotal(values: { amount: string; interest: string; fine: string; discount: string }): number {
  const cents = (text: string) => Math.round(Number(((Number(parseDecimal(text)) || 0) * 100).toPrecision(15)));
  return cents(values.amount) + cents(values.interest) + cents(values.fine) - cents(values.discount);
}

/** The installments typed (pt-BR) whose sum must equal the total: the difference in cents. */
export function installmentsGap(total: string, rows: { amount: string }[]): number {
  const cents = (text: string) => Math.round(Number(((Number(parseDecimal(text)) || 0) * 100).toPrecision(15)));
  return cents(total) - rows.reduce((sum, row) => sum + cents(row.amount), 0);
}

export const moneyInput = (value: string | null | undefined) => (value && toNumber(value) ? decimalText(String(toNumber(value).toFixed(2))) : '');

function useOptions<T>(key: string, path: string, query: Record<string, string | number>, permission: string) {
  const { company, can } = useAuth();
  return useQuery({
    queryKey: [key, company?.id, 'options', query],
    queryFn: ({ signal }) => api.get<T[]>(path, { size: 500, ...query }, { signal }),
    enabled: !!company && can(permission),
    staleTime: STALE.register,
  });
}

export const useAccounts = () => useOptions<Account>('financial-accounts', '/financial-accounts', { sort: 'name', active: 'true' }, 'financial_accounts.read');
export const useCategories = (kind: 'income' | 'expense') =>
  useOptions<Category>('financial-categories', '/financial-categories', { sort: 'code', kind, active: 'true' }, 'financial_categories.read');
export const useCostCenters = () => useOptions<{ id: string; name: string }>('cost-centers', '/cost-centers', { sort: 'name', active: 'true' }, 'cost_centers.read');

/** The name of the partner of a title (undefined while it loads). */
export function usePartnerName(id: string | null | undefined): string | undefined {
  const names = usePartnerNames([id]);
  return id ? names.get(id) : undefined;
}
