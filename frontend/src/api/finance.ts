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

export type TitleKind = 'receivable' | 'payable';
export type TitleStatus = 'open' | 'partial' | 'paid' | 'cancelled';
export type Direction = 'credit' | 'debit';

export interface TitleInstallment {
  id?: string;
  installmentNumber?: number;
  installmentsCount?: number;
  dueDate: string;
  amount: string;
  paidAmount?: string;
  interestAmount?: string;
  fineAmount?: string;
  discountAmount?: string;
  status?: TitleStatus;
  paymentMethodId?: string | null;
  paidAt?: string | null;
}

export interface FinancialTitle {
  id: string;
  code: string;
  kind: TitleKind;
  partnerId: string | null;
  description: string;
  categoryId: string;
  costCenterId: string | null;
  storeId: string | null;
  issueDate: string;
  competenceDate: string | null;
  totalAmount: string;
  paidAmount: string;
  status: TitleStatus;
  documentNumber: string | null;
  sourceType: string | null;
  sourceId: string | null;
  notes: string | null;
  cancelledAt: string | null;
  cancelReason: string | null;
  installments: TitleInstallment[];
}

export interface InstallmentView {
  id: string;
  titleId: string;
  titleCode: string;
  kind: TitleKind;
  description: string;
  partnerId: string | null;
  partnerName: string | null;
  categoryId: string;
  installmentNumber: number;
  installmentsCount: number;
  dueDate: string;
  amount: string;
  paidAmount: string;
  remaining: string;
  status: TitleStatus;
  overdue: boolean;
  paidAt: string | null;
  paymentMethodId: string | null;
  sourceType: string | null;
  sourceId: string | null;
}

export interface Account {
  id: string;
  name: string;
  kind: string;
  storeId: string | null;
  bankName: string | null;
  agency: string | null;
  accountNumber: string | null;
  currentBalance: string;
  color: string | null;
  active: boolean;
}

export interface Transaction {
  id: string;
  accountId: string;
  direction: Direction;
  amount: string;
  balanceAfter?: string | null;
  transactionDate: string;
  description: string | null;
  kind: string;
  categoryId: string | null;
  partnerId: string | null;
  installmentId: string | null;
  transferId: string | null;
  cashSessionId: string | null;
  reversalOf: string | null;
  reversedAt: string | null;
  createdAt: string;
  createdBy: string | null;
}

export interface Statement {
  accountId: string;
  name: string;
  dateFrom: string;
  dateTo: string;
  openingBalance: string;
  credits: string;
  debits: string;
  closingBalance: string;
  transactions: Transaction[];
}

export interface Category {
  id: string;
  parentId: string | null;
  code: string | null;
  name: string;
  kind: 'income' | 'expense';
  active: boolean;
}

export interface Transfer {
  id: string;
  fromAccountId: string;
  toAccountId: string;
  amount: string;
  transferDate: string;
  description: string | null;
  createdAt?: string;
}

export interface MethodTotal {
  paymentMethodId: string;
  name: string;
  kind: string;
  amount: string;
}

export interface CashSessionView {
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
  closingSummary: MethodTotal[] | null;
  notes: string | null;
}

export interface CashSummary {
  id: string;
  status: 'open' | 'closed';
  openingAmount: string;
  cashSales: string;
  supplies: string;
  withdrawals: string;
  expected: string;
  methods: MethodTotal[];
}

export const TITLE_KIND: Record<TitleKind, string> = { receivable: 'A receber', payable: 'A pagar' };
export const TITLE_STATUS: Record<TitleStatus, string> = { open: 'Em aberto', partial: 'Pago em parte', paid: 'Pago', cancelled: 'Cancelado' };
export const INSTALLMENT_STATUS: Record<TitleStatus, string> = { open: 'Em aberto', partial: 'Paga em parte', paid: 'Paga', cancelled: 'Cancelada' };
export const TRANSACTION_KIND: Record<string, string> = {
  settlement: 'Baixa',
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
const NOT_REVERSIBLE = ['transfer', 'cash_opening', 'cash_withdrawal', 'cash_supply', 'cash_closing_adjustment', 'reversal'];
export const reversibleTransaction = (transaction: Pick<Transaction, 'kind' | 'reversedAt'>) => !NOT_REVERSIBLE.includes(transaction.kind) && !transaction.reversedAt;

/** The page of the document behind a title. */
export function titleSource(title: Pick<FinancialTitle, 'sourceType' | 'sourceId'>): { to: string; label: string } | null {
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
