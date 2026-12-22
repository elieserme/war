// Mirrors AuthResponse.cs and MeResponse.cs in the active backend.
export interface UserView {
  id: string;
  name: string;
  email: string;
  phone: string | null;
  locale: string;
  mfaEnabled: boolean;
  avatarUrl: string | null;
  avatarThumbUrl: string | null;
}

export interface CompanyView {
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

export interface MeResponse {
  user: UserView;
  company: CompanyView;
  roles: string[];
  permissions: string[];
  companies: CompanyAccess[];
  stores: string[];
}

export interface AuthResponse extends MeResponse {
  accessToken: string;
  accessTokenExpiresAt: string;
  refreshToken: string;
  refreshTokenExpiresAt: string;
}

export interface MfaChallenge {
  mfaRequired: true;
  challenge: string;
  challengeExpiresAt: string;
}

export type SignInResult = AuthResponse | MfaChallenge;

// Only explicit grants are usable, including when rows came from offline storage.
export function visibleStores<T extends {id: string}>(rows: T[], grants: string[] | undefined): T[] {
  const allowed = new Set(grants);
  return rows.filter((row) => allowed.has(row.id));
}

export function storePreference(userId?: string, companyId?: string): string | undefined {
  return userId && companyId ? `decisao.store.${userId}.${companyId}` : undefined;
}

export interface InvitationPreview {
  companyName: string;
  email: string;
  hasAccount: boolean;
  expiresAt: string;
}

export type InvitationAcceptance =
  | {name: string; password: string}
  | {name?: never; password: string}
  | {name?: never; password?: never};

export interface FactorVerification {
  challenge: string;
  code: string;
}
