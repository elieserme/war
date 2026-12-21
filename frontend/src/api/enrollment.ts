// ERP account enrollment, distinct from platform administrators.
export const taxRegimes = ['mei', 'simples_nacional', 'simples_excesso', 'lucro_presumido', 'lucro_real'] as const;
export type TaxRegime = (typeof taxRegimes)[number];

export interface Address {
  zipCode?: string;
  street?: string;
  number?: string;
  complement?: string;
  district?: string;
  city?: string;
  cityIbgeCode?: string;
  state?: string;
}

export interface SignUpRequest {
  user: {
    name: string;
    email: string;
    password: string;
    phone?: string;
    acceptTerms: boolean;
  };
  company: {
    cnpj: string;
    legalName: string;
    tradeName: string;
    taxRegime?: TaxRegime;
    stateRegistration?: string;
    email?: string;
    phone?: string;
    address?: Address;
  };
  referralCode?: string;
}

export interface MfaStatus {
  enabled: boolean;
  enabledAt: string | null;
  recoveryCodesLeft: number;
}

export interface MfaSetup {
  secret: string;
  otpauthUrl: string;
}

export interface RecoveryBatch {
  recoveryCodes: string[];
}

export interface InviteInput {
  email: string;
  name?: string;
  roleIds: string[];
  storeIds: string[];
}

export interface Invitation {
  id: string;
  email: string;
  name: string | null;
  roleIds: string[];
  storeIds: string[];
  status: 'pending' | 'accepted' | 'revoked' | 'expired';
  expiresAt: string;
  createdAt: string;
  acceptedAt: string | null;
}
