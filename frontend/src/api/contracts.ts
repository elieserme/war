/**
 * The contracts of the sale and of the service order (04 §8.1): the text each company
 * personalized (/contract-templates, one per kind) and the texts of the platform with the fields
 * of each kind (/contract-templates/defaults). The print of the sale and of the order brings the
 * contract already filled (contract of SalesPrint and ServiceOrderPrint).
 */
import { useQuery } from '@tanstack/react-query';
import { useAuth } from '@/auth/auth-context';
import { api } from './client';
import type { Schema } from './types';

export type ContractTemplate = Schema<'ContractTemplate'>;
export type ContractKind = ContractTemplate['kind'];
export type ContractDefault = Schema<'ContractTemplateDefault'>;
export type ContractField = ContractDefault['fields'][number];
export type PrintContract = Schema<'PrintContract'>;

export const CONTRACT_KINDS: { value: ContractKind; label: string; description: string }[] = [
  { value: 'service_order', label: 'Ordem de serviço', description: 'Contrato de prestação de serviços, impresso na abertura da OS para o cliente assinar.' },
  { value: 'sale', label: 'Venda', description: 'Contrato de compra e venda, impresso com o pedido de venda (A4).' },
];

/** The groups of the fields in the editor, by the start of the key. */
export const FIELD_GROUPS: { prefix: string; label: string }[] = [
  { prefix: 'cliente.', label: 'Cliente' },
  { prefix: 'os.', label: 'Ordem de serviço' },
  { prefix: 'venda.', label: 'Venda' },
  { prefix: 'empresa.', label: 'Empresa' },
  { prefix: '', label: 'Outros' },
];

/** The fields grouped as FIELD_GROUPS, the empty groups left out. */
export function groupFields(fields: ContractField[]): { label: string; fields: ContractField[] }[] {
  const left = [...fields];
  const groups: { label: string; fields: ContractField[] }[] = [];
  for (const group of FIELD_GROUPS) {
    const taken = left.filter((field) => field.key.startsWith(group.prefix));
    for (const field of taken) left.splice(left.indexOf(field), 1);
    if (taken.length) groups.push({ label: group.label, fields: taken });
  }
  return groups;
}

export function useContractTemplates() {
  const { company } = useAuth();
  return useQuery({
    queryKey: ['contract-templates', company?.id],
    queryFn: ({ signal }) => api.get<ContractTemplate[]>('/contract-templates', { size: 10 }, { signal }),
    enabled: !!company,
  });
}

export function useContractDefaults() {
  const { company } = useAuth();
  return useQuery({
    queryKey: ['contract-templates', company?.id, 'defaults'],
    queryFn: ({ signal }) => api.get<ContractDefault[]>('/contract-templates/defaults', undefined, { signal }),
    enabled: !!company,
    staleTime: Infinity,
  });
}
