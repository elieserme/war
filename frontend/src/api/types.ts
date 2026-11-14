/** Types of the API (its OpenAPI document, GET /openapi/v1.json; 04-endpoints-e-regras.md). */

export interface UserView {
  id: string;
  name: string;
  email: string;
  phone?: string | null;
  locale?: string | null;
  avatarUrl: string | null;
  avatarThumbUrl: string | null;
}

export interface CompanyView {
  /** The id of the company is its CNPJ (or CPF) without the mask: the tenant. */
  id: string;
  cnpj: string;
  legalName: string;
  tradeName: string;
  logoUrl: string | null;
  logoThumbUrl: string | null;
}

export interface CompanyAccess {
  tenantId: string;
  cnpj: string;
  tradeName: string;
  roles: string[];
}

export interface AuthResponse {
  accessToken: string;
  accessTokenExpiresAt: string;
  refreshToken: string;
  refreshTokenExpiresAt: string;
  user: UserView;
  company: CompanyView;
  roles: string[];
  /** ["*"] for the owner. */
  permissions: string[];
  companies: CompanyAccess[];
}

export interface MeResponse {
  user: UserView;
  company: CompanyView;
  roles: string[];
  permissions: string[];
  /** The stores of the membership; empty = every store. */
  stores: string[];
  companies: CompanyAccess[];
}

/** Body of the errors (application/problem+json, 02 §8.2, already normalized in client.ts). */
export interface Problem {
  type?: string;
  title?: string;
  status?: number;
  /** The end of `type` (`https://decisao.net/errors/<código>`); the client derives it in problemOf. */
  code?: string;
  detail?: string;
  /** Errors by field of a 422 (the list of the RFC 9457 is already converted: the key loses the prefix of the origin). */
  errors?: Record<string, string[]>;
  /** The request id (the `instance` of the RFC 9457, the same value of the header X-Request-Id). */
  instance?: string;
}

export interface Address {
  zipCode: string;
  street: string;
  number?: string;
  complement?: string;
  district: string;
  city: string;
  cityIbgeCode: string;
  state: string;
}

export type TaxRegime = 'mei' | 'simples_nacional' | 'simples_excesso' | 'lucro_presumido' | 'lucro_real';

export interface SignUpRequest {
  user: { name: string; email: string; password: string; phone?: string; acceptTerms: boolean };
  company: {
    cnpj: string;
    legalName: string;
    tradeName: string;
    taxRegime: TaxRegime;
    stateRegistration?: string;
    email?: string;
    phone?: string;
    address: Address;
  };
}

export interface CnpjLookup {
  cnpj: string;
  legalName: string;
  tradeName: string | null;
  status: string | null;
  email: string | null;
  phone: string | null;
  address: Partial<Address> | null;
}

export interface InvitationPreview {
  companyName: string;
  email: string;
  hasAccount: boolean;
  expiresAt: string;
}

export interface SessionView {
  familyId: string;
  companyId: string;
  companyName: string;
  startedAt: string;
  lastUsedAt: string;
  expiresAt: string;
  userAgent: string;
  ip: string;
  current: boolean;
}

export interface EnumValue {
  value: string;
  label: string;
}

export type Enums = Record<string, EnumValue[]>;

/** Money and quantities travel as decimal strings ("12.50"). */
export type Decimal = string;

export interface DashboardFigures {
  count: number;
  total: Decimal;
  averageTicket: Decimal;
}

export interface DashboardSummary {
  dateFrom: string;
  dateTo: string;
  sales: { current: DashboardFigures; previous: DashboardFigures; totalChangePercent: Decimal | null };
  serviceOrders: { status: string; count: number }[] | null;
  receivable: { today: Decimal; overdue: Decimal } | null;
  payable: { today: Decimal; overdue: Decimal } | null;
  accounts: { id: string; name: string; kind: string; balance: Decimal }[] | null;
  lowStock: number;
  topProducts: { productId: string; sku: string; name: string; quantity: Decimal; total: Decimal }[];
}

export interface SalesChartPoint {
  date: string;
  count: number;
  total: Decimal;
}

export interface Store {
  id: string;
  name: string;
  cnpj?: string | null;
}

export type DashboardPeriod = 'today' | '7d' | '30d' | 'month' | 'custom';

/** A page of a list (02 §8.1): rows and the total of X-Total-Count. */
export interface Page<T> {
  rows: T[];
  total: number;
}
