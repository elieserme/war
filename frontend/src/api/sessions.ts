// Maintained against the active API. See AdministrationTests and SalesTests.
export interface SessionView {
  familyId: string;
  companyId: string;
  companyName: string;
  startedAt: string;
  lastUsedAt: string;
  expiresAt: string;
  userAgent: string | null;
  ip: string | null;
  current: boolean;
}

export interface CashSession {
  id: string;
  storeId: string;
  operatorId: string;
  financialAccountId: string;
  openedAt: string;
  closedAt: string | null;
  status: 'open' | 'closed';
  notes: string | null;
  openingAmount: string;
  supplies: string;
  withdrawals: string;
  cashSales: string;
  refunds: string;
  expected: string;
  closingAmountDeclared: string | null;
  difference: string | null;
}

export interface CashSummary extends CashSession {
  methods: {paymentMethodId: string; kind: string; name: string; amount: string}[];
  pendingDevices: {id: string; number: number; name: string | null; pending: number; lastSeenAt: string}[];
}
