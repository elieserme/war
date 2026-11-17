/** pt-BR formats of the values of the API (instants in ISO 8601, CNPJ as 14 characters). */
export const LOCALE = "pt-BR";

const empty = (value: unknown) => value === null || value === undefined || value === "";

const integer = new Intl.NumberFormat(LOCALE, { maximumFractionDigits: 0 });

export const formatInteger = (value: unknown): string => (empty(value) ? "—" : integer.format(Number(value)));

export const formatDateTime = (value: unknown): string =>
  empty(value) ? "—" : new Date(String(value)).toLocaleString(LOCALE, { dateStyle: "short", timeStyle: "short" });

export const formatDate = (value: unknown): string =>
  empty(value) ? "—" : new Date(String(value)).toLocaleDateString(LOCALE);

/** A CNPJ (numeric or alphanumeric) as 00.000.000/0000-00. */
export const formatCnpj = (value: unknown): string => {
  const text = String(value ?? "");
  return text.length === 14 ? `${text.slice(0, 2)}.${text.slice(2, 5)}.${text.slice(5, 8)}/${text.slice(8, 12)}-${text.slice(12)}` : text || "—";
};

export const ROLE_LABEL: Record<string, string> = {
  owner: "Dono",
  admin: "Administrador",
  manager: "Gerente",
  seller: "Vendedor",
  cashier: "Caixa",
  technician: "Técnico",
  stockist: "Estoquista",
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
  "account.created": "Operador criado",
  "account.updated": "Operador alterado",
  "account.blocked": "Operador bloqueado",
  "account.unblocked": "Operador desbloqueado",
};
