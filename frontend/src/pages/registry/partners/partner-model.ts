/**
 * The partner (customer and/or supplier) of the API (03 §4, api/internal/registers/partners.go)
 * and its form: the values of the form are strings, toBody makes the body of POST/PUT.
 */
import { z } from 'zod';
import { formatCnpj, isValidCnpj, isValidCpf, normalizeCnpj } from '@/shared/documents';
import { decimalText, formatCep, formatCpf, formatPhone, parseDecimal } from '@/shared/format';
import { digits } from '@/shared/schemas';

export type PersonType = 'individual' | 'company';
export type IeIndicator = 'contributor' | 'exempt' | 'non_contributor';
export type AddressKind = 'main' | 'billing' | 'shipping' | 'other';

export interface PartnerAddress {
  id?: string;
  kind: AddressKind;
  zipCode: string | null;
  street: string;
  number: string | null;
  complement: string | null;
  district: string | null;
  city: string;
  cityIbgeCode: string | null;
  state: string;
  country: string;
  isDefault: boolean;
}

export interface PartnerContact {
  id?: string;
  name: string;
  role: string | null;
  email: string | null;
  phone: string | null;
  notes: string | null;
}

export interface Partner {
  id: string;
  code: string | null;
  personType: PersonType;
  document: string | null;
  name: string;
  tradeName: string | null;
  stateRegistration: string | null;
  ieIndicator: IeIndicator;
  municipalRegistration: string | null;
  birthDate: string | null;
  email: string | null;
  phone: string | null;
  mobile: string | null;
  whatsapp: string | null;
  isCustomer: boolean;
  isSupplier: boolean;
  creditLimit: string | null;
  defaultPaymentTermId: string | null;
  notes: string | null;
  tags: string[];
  active: boolean;
  addresses: PartnerAddress[];
  contacts: PartnerContact[];
}

export interface PartnerSummary {
  totalSold: string;
  salesCount: number;
  lastSaleAt: string | null;
  totalPurchased: string;
  receiptsCount: number;
  openReceivable: string;
  overdueReceivable: string;
  openPayable: string;
  openServiceOrders: number;
}

export const PERSON_TYPES = [
  { value: 'company', label: 'Pessoa jurídica' },
  { value: 'individual', label: 'Pessoa física' },
];

export const IE_INDICATORS = [
  { value: 'contributor', label: 'Contribuinte do ICMS' },
  { value: 'exempt', label: 'Contribuinte isento' },
  { value: 'non_contributor', label: 'Não contribuinte' },
];

export const ADDRESS_KINDS = [
  { value: 'main', label: 'Principal' },
  { value: 'billing', label: 'Cobrança' },
  { value: 'shipping', label: 'Entrega' },
  { value: 'other', label: 'Outro' },
];

export const label = (options: { value: string; label: string }[], value: string | null | undefined) =>
  options.find((option) => option.value === value)?.label ?? value ?? '—';

/** The labels of the fields, for the history (audit-timeline). */
export const PARTNER_FIELDS: Record<string, string> = {
  code: 'Código',
  personType: 'Tipo de pessoa',
  document: 'CPF/CNPJ',
  name: 'Nome',
  tradeName: 'Nome fantasia',
  stateRegistration: 'Inscrição estadual',
  ieIndicator: 'Indicador de IE',
  municipalRegistration: 'Inscrição municipal',
  birthDate: 'Nascimento',
  email: 'E-mail',
  phone: 'Telefone',
  mobile: 'Celular',
  whatsapp: 'WhatsApp',
  isCustomer: 'Cliente',
  isSupplier: 'Fornecedor',
  creditLimit: 'Limite de crédito',
  defaultPaymentTermId: 'Condição de pagamento',
  notes: 'Observações',
  tags: 'Etiquetas',
  active: 'Situação',
  addresses: 'Endereços',
  contacts: 'Contatos',
};

export const formatDocument = (personType: PersonType, document: string | null | undefined) =>
  !document ? '—' : personType === 'individual' ? formatCpf(document) : formatCnpj(document);

const phone = z
  .string()
  .refine((value) => [0, 10, 11].includes(digits(value).length), 'Telefone com DDD: 10 ou 11 dígitos.');

const addressSchema = z.object({
  id: z.string().optional(),
  kind: z.enum(['main', 'billing', 'shipping', 'other']),
  zipCode: z.string().refine((value) => [0, 8].includes(digits(value).length), 'CEP deve ter 8 dígitos.'),
  street: z.string().trim().min(1, 'Informe o logradouro.').max(255),
  number: z.string().max(20),
  complement: z.string().max(255),
  district: z.string().max(255),
  city: z.string().trim().min(1, 'Informe a cidade.').max(255),
  cityIbgeCode: z.string(),
  state: z.string().length(2, 'Informe a UF.'),
  isDefault: z.boolean(),
});

const contactSchema = z.object({
  id: z.string().optional(),
  name: z.string().trim().min(1, 'Informe o nome.').max(255),
  role: z.string().max(255),
  email: z.union([z.literal(''), z.string().trim().email('E-mail inválido.')]),
  phone,
  notes: z.string().max(5000),
});

export const partnerSchema = z
  .object({
    personType: z.enum(['individual', 'company']),
    document: z.string(),
    code: z.string().max(50),
    name: z.string().trim().min(1, 'Informe o nome.').max(255),
    tradeName: z.string().max(255),
    stateRegistration: z.string().max(30),
    ieIndicator: z.enum(['contributor', 'exempt', 'non_contributor']),
    municipalRegistration: z.string().max(30),
    birthDate: z.string(),
    email: z.union([z.literal(''), z.string().trim().email('E-mail inválido.')]),
    phone,
    mobile: phone,
    whatsapp: phone,
    isCustomer: z.boolean(),
    isSupplier: z.boolean(),
    creditLimit: z.string().refine((value) => !value.trim() || parseDecimal(value) !== null, 'Valor inválido.'),
    defaultPaymentTermId: z.string(),
    notes: z.string().max(5000),
    tags: z.string(),
    active: z.boolean(),
    addresses: z.array(addressSchema),
    contacts: z.array(contactSchema),
  })
  .superRefine((value, ctx) => {
    if (value.document.trim()) {
      const valid = value.personType === 'individual' ? isValidCpf(digits(value.document)) : isValidCnpj(normalizeCnpj(value.document));
      if (!valid) ctx.addIssue({ code: 'custom', path: ['document'], message: value.personType === 'individual' ? 'CPF inválido.' : 'CNPJ inválido.' });
    }
    if (!value.isCustomer && !value.isSupplier) {
      ctx.addIssue({ code: 'custom', path: ['isCustomer'], message: 'Marque cliente, fornecedor ou os dois.' });
    }
  });

export type PartnerValues = z.infer<typeof partnerSchema>;

export const emptyAddress = (isDefault = false): PartnerValues['addresses'][number] => ({
  kind: 'main',
  zipCode: '',
  street: '',
  number: '',
  complement: '',
  district: '',
  city: '',
  cityIbgeCode: '',
  state: '',
  isDefault,
});

export const emptyContact = (): PartnerValues['contacts'][number] => ({ name: '', role: '', email: '', phone: '', notes: '' });

const text = (value: string | null | undefined) => value ?? '';

export function partnerToValues(partner?: Partner | null): PartnerValues {
  return {
    personType: partner?.personType ?? 'company',
    document: partner?.document ? formatDocument(partner.personType, partner.document) : '',
    code: text(partner?.code),
    name: text(partner?.name),
    tradeName: text(partner?.tradeName),
    stateRegistration: text(partner?.stateRegistration),
    ieIndicator: partner?.ieIndicator ?? 'non_contributor',
    municipalRegistration: text(partner?.municipalRegistration),
    birthDate: text(partner?.birthDate),
    email: text(partner?.email),
    phone: partner?.phone ? formatPhone(partner.phone) : '',
    mobile: partner?.mobile ? formatPhone(partner.mobile) : '',
    whatsapp: partner?.whatsapp ? formatPhone(partner.whatsapp) : '',
    isCustomer: partner?.isCustomer ?? true,
    isSupplier: partner?.isSupplier ?? false,
    creditLimit: decimalText(partner?.creditLimit),
    defaultPaymentTermId: text(partner?.defaultPaymentTermId),
    notes: text(partner?.notes),
    tags: (partner?.tags ?? []).join(', '),
    active: partner?.active ?? true,
    addresses: (partner?.addresses ?? []).map((address) => ({
      id: address.id,
      kind: address.kind,
      zipCode: address.zipCode ? formatCep(address.zipCode) : '',
      street: address.street,
      number: text(address.number),
      complement: text(address.complement),
      district: text(address.district),
      city: address.city,
      cityIbgeCode: text(address.cityIbgeCode),
      state: address.state,
      isDefault: address.isDefault,
    })),
    contacts: (partner?.contacts ?? []).map((contact) => ({
      id: contact.id,
      name: contact.name,
      role: text(contact.role),
      email: text(contact.email),
      phone: contact.phone ? formatPhone(contact.phone) : '',
      notes: text(contact.notes),
    })),
  };
}

const optional = (value: string) => (value.trim() ? value.trim() : null);
const optionalDigits = (value: string) => optional(digits(value));

/** The body of POST /partners and PUT /partners/{id}. */
export function valuesToBody(values: PartnerValues): Omit<Partner, 'id'> {
  const document = values.document.trim()
    ? values.personType === 'individual'
      ? digits(values.document)
      : normalizeCnpj(values.document)
    : null;
  // One default address: the first marked, or the first one
  const defaultIndex = Math.max(0, values.addresses.findIndex((address) => address.isDefault));
  return {
    code: optional(values.code),
    personType: values.personType,
    document,
    name: values.name.trim(),
    tradeName: optional(values.tradeName),
    stateRegistration: optional(values.stateRegistration),
    ieIndicator: values.ieIndicator,
    municipalRegistration: optional(values.municipalRegistration),
    birthDate: values.personType === 'individual' ? optional(values.birthDate) : null,
    email: optional(values.email.toLowerCase()),
    phone: optionalDigits(values.phone),
    mobile: optionalDigits(values.mobile),
    whatsapp: optionalDigits(values.whatsapp),
    isCustomer: values.isCustomer,
    isSupplier: values.isSupplier,
    creditLimit: parseDecimal(values.creditLimit) ?? '0',
    defaultPaymentTermId: optional(values.defaultPaymentTermId),
    notes: optional(values.notes),
    tags: [...new Set(values.tags.split(',').map((tag) => tag.trim()).filter(Boolean))],
    active: values.active,
    addresses: values.addresses.map((address, index) => ({
      ...(address.id ? { id: address.id } : {}),
      kind: address.kind,
      zipCode: optionalDigits(address.zipCode),
      street: address.street.trim(),
      number: optional(address.number),
      complement: optional(address.complement),
      district: optional(address.district),
      city: address.city.trim(),
      cityIbgeCode: optional(address.cityIbgeCode),
      state: address.state,
      country: 'BR',
      isDefault: index === defaultIndex,
    })),
    contacts: values.contacts.map((contact) => ({
      ...(contact.id ? { id: contact.id } : {}),
      name: contact.name.trim(),
      role: optional(contact.role),
      email: optional(contact.email.toLowerCase()),
      phone: optionalDigits(contact.phone),
      notes: optional(contact.notes),
    })),
  };
}
