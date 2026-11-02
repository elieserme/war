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
