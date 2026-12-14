/** pt-BR formats of the values of the API (instants in ISO 8601, CNPJ as 14 characters). */
export const LOCALE = "pt-BR";

const empty = (value: unknown) => value === null || value === undefined || value === "";

const integer = new Intl.NumberFormat(LOCALE, { maximumFractionDigits: 0 });

export const formatInteger = (value: unknown): string => (empty(value) ? "—" : integer.format(Number(value)));

export const formatDateTime = (value: unknown): string =>
  empty(value) ? "—" : new Date(String(value)).toLocaleString(LOCALE, { dateStyle: "short", timeStyle: "short" });

/** Calendar date (YYYY-MM-DD) formatted directly without UTC timezone shift; timestamps formatted in local time. */
export const formatDate = (value: unknown): string => {
  if (empty(value)) return "—";
  const text = String(value);
  if (/^\d{4}-\d{2}-\d{2}$/.test(text)) {
    const [year, month, day] = text.split("-");
    return `${day}/${month}/${year}`;
  }
  return new Date(text).toLocaleDateString(LOCALE);
};

/**
 * The calendar date (YYYY-MM-DD) that many days from today, in the browser's zone. Never
 * toISOString(): it is the day in UTC, already tomorrow in Brazil from 21:00.
 */
export const daysFromToday = (days: number): string => {
  const date = new Date();
  date.setDate(date.getDate() + days);
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
};

/** A CNPJ (numeric or alphanumeric) as 00.000.000/0000-00. */
export const formatCnpj = (value: unknown): string => {
  const raw = String(value ?? "").trim();
  const clean = raw.replace(/[^0-9A-Za-z]/g, "").toUpperCase();
  return clean.length === 14 ? `${clean.slice(0, 2)}.${clean.slice(2, 5)}.${clean.slice(5, 8)}/${clean.slice(8, 12)}-${clean.slice(12)}` : raw || "—";
};

export const ROLE_LABEL: Record<string, string> = {
  owner: "Proprietário",
  admin: "Administrador",
  manager: "Gerente",
  seller: "Vendedor",
  cashier: "Caixa",
  technician: "Técnico",
  stock_keeper: "Estoquista",
  stockist: "Estoquista",
  finance: "Financeiro",
  financial: "Financeiro",
  buyer: "Comprador",
};

export const roleLabel = (code: string) => ROLE_LABEL[code] ?? code;

export const ACTION_LABEL: Record<string, string> = {
  signin: "Entrou",
  "mfa.enabled": "Ativou o segundo fator",
  "mfa.reset": "Segundo fator removido",
  "password.changed": "Trocou a senha",
  "company.blocked": "Empresa bloqueada",
  "company.unblocked": "Empresa desbloqueada",
  "user.blocked": "Conta bloqueada",
  "user.unblocked": "Conta desbloqueada",
  "user.signed_out": "Sessões encerradas",
  "user.mfa_reset": "Verificação em duas etapas desativada",
  "account.created": "Conta criada",
  "partner.created": "Parceiro cadastrado",
  "partner.updated": "Parceiro alterado",
  "partner.payout": "Repasse ao parceiro",
  "company.partner": "Parceiro da empresa trocado",
  "account.updated": "Operador alterado",
  "account.blocked": "Operador bloqueado",
  "account.unblocked": "Operador desbloqueado",
  "plan.created": "Plano criado",
  "plan.updated": "Plano alterado",
  "subscription.plan_changed": "Plano da empresa trocado",
  "subscription.trial_extended": "Teste prorrogado",
  "subscription.discount_changed": "Desconto alterado",
  "credit.granted": "Crédito concedido",
  "invoice.refunded": "Fatura reembolsada",
  "invoice.marked_paid": "Baixa manual da fatura",
  "invoice.due_changed": "Vencimento alterado",
  "fiscal.settings_updated": "Emitente fiscal alterado",
  "fiscal.certificate_uploaded": "Certificado da plataforma enviado",
  "fiscal.certificate_removed": "Certificado da plataforma removido",
  "fiscal.invoice_nfse_issued": "NFS-e da fatura emitida",
  "fiscal.invoice_nfse_cancelled": "NFS-e da fatura cancelada",
  "support.ticket_opened": "Chamado aberto",
  "support.ticket_replied": "Chamado respondido",
  "support.ticket_closed": "Chamado encerrado",
  "contact.replied": "Contato respondido",
  "contact.closed": "Contato encerrado",
  "contact.reopened": "Contato reaberto",
};

const money = new Intl.NumberFormat(LOCALE, { style: "currency", currency: "BRL" });

/** A decimal of the API ("79.90") in reais. */
export const formatMoney = (value: unknown): string => (empty(value) ? "—" : money.format(Number(value)));

/** A limit of a plan: the number, or "Sem limite". */
export const limitText = (value: number | null | undefined): string => (value === null || value === undefined ? "Sem limite" : formatInteger(value));

export const SUBSCRIPTION_STATUS: Record<string, { label: string; color: "success" | "error" | "warning" | "default" | "info" }> = {
  trialing: { label: "Em teste", color: "info" },
  active: { label: "Em dia", color: "success" },
  past_due: { label: "Vencida", color: "warning" },
  read_only: { label: "Somente leitura", color: "error" },
  canceled: { label: "Cancelada", color: "default" },
};

export const INVOICE_STATUS: Record<string, { label: string; color: "success" | "error" | "warning" | "default" | "info" }> = {
  open: { label: "Em aberto", color: "info" },
  paid: { label: "Paga", color: "success" },
  refunded: { label: "Reembolsada", color: "default" },
  void: { label: "Cancelada", color: "default" },
  overdue: { label: "Vencida", color: "warning" },
};

export const PAYMENT_METHOD: Record<string, string> = {
  pix: "Pix",
  credit_card: "Cartão de crédito",
  debit_card: "Cartão de débito",
  boleto: "Boleto",
  account_money: "Saldo Mercado Pago",
  manual: "Baixa manual",
  credit: "Créditos",
};

export const paymentMethod = (value: string | null | undefined) => (value ? (PAYMENT_METHOD[value] ?? value) : "—");

/** A period of an invoice: 16/11/2026 a 16/12/2026. */
export const formatPeriod = (start: string, end: string) => `${formatDate(start)} a ${formatDate(end)}`;
