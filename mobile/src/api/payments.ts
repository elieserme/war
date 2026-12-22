// Tender in the active API. Keep decimal inputs as strings when replaying offline sales.
export interface ScheduledDue {
  paymentTermId: string;
  name: string;
  dueDate: string;
  amount: string;
}

export interface SalesPayment {
  schedule?: ScheduledDue[];
  paymentMethodId: string;
  amount: string;
  id?: string;
  installments?: number;
  receivedAmount?: string | null;
  firstDueDate?: string | null;
  authorizationCode?: string | null;
  cardBrand?: string | null;
  pixTxid?: string | null;
  notes?: string | null;
}
