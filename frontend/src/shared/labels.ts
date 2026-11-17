/** Labels of codes that come without one (the system roles of the seed, api/internal/auth/catalog). */
const ROLES: Record<string, string> = {
  owner: 'Proprietário',
  admin: 'Administrador',
  manager: 'Gerente',
  seller: 'Vendedor',
  technician: 'Técnico',
  stock_keeper: 'Estoquista',
  finance: 'Financeiro',
};

/** The label of a role: a custom role of the company (no label here) shows its code. */
export const roleLabel = (role: string): string => ROLES[role] ?? role;

/** The labels of GET /enums that the screens need before it loads (api/internal/util/enums.go). */
export const SERVICE_ORDER_STATUS: Record<string, string> = {
  open: 'Aberta',
  diagnosing: 'Em diagnóstico',
  awaiting_approval: 'Aguardando aprovação',
  approved: 'Aprovada',
  in_progress: 'Em execução',
  awaiting_parts: 'Aguardando peças',
  completed: 'Concluída',
  delivered: 'Entregue',
  cancelled: 'Cancelada',
};

export const FINANCIAL_ACCOUNT_KIND: Record<string, string> = {
  cash: 'Caixa',
  checking: 'Conta corrente',
  savings: 'Poupança',
  digital_wallet: 'Carteira digital',
  card_receivables: 'Recebíveis de cartão',
  investment: 'Investimento',
};

export const PAYMENT_METHOD_KIND: Record<string, string> = {
  cash: 'Dinheiro',
  pix: 'Pix',
  debit_card: 'Cartão de débito',
  credit_card: 'Cartão de crédito',
  bank_slip: 'Boleto',
  bank_transfer: 'Transferência',
  store_credit: 'Crédito na loja',
  voucher: 'Vale',
  other: 'Outra',
};

/** The line of the DRE (income statement) of a financial category. */
export const DRE_GROUP: Record<string, string> = {
  gross_revenue: 'Receita bruta',
  deductions: 'Deduções da receita',
  cogs: 'Custo das mercadorias e serviços',
  operating_expenses: 'Despesas operacionais',
  financial_income: 'Receitas financeiras',
  financial_expenses: 'Despesas financeiras',
  other: 'Outros',
};

export const TAX_REGIME: Record<string, string> = {
  mei: 'MEI',
  simples_nacional: 'Simples Nacional',
  simples_excesso: 'Simples Nacional (excesso de sublimite)',
  lucro_presumido: 'Lucro Presumido',
  lucro_real: 'Lucro Real',
};

/** The options of a select from a map of labels. */
export const optionsOf = (labels: Record<string, string>) =>
  Object.entries(labels).map(([value, label]) => ({ value, label }));
