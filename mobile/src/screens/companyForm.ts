export type CompanyGroup = {
  canCreate: boolean;
  canEdit: boolean;
  companies: {id: string; legalName: string; tradeName: string; billing: boolean}[];
};

export const regimes = [
  {value: 'simples_nacional', label: 'Simples Nacional'},
  {value: 'mei', label: 'MEI'},
  {value: 'simples_excesso', label: 'Simples em excesso'},
  {value: 'lucro_presumido', label: 'Lucro presumido'},
  {value: 'lucro_real', label: 'Lucro real'},
];

export function companyPayload(create: boolean, document: string, legal: string, trade: string, taxRegime: string) {
  const names = {legalName: legal.trim(), tradeName: trade.trim()};
  if (!names.legalName || !names.tradeName) return null;
  if (!create) return names;
  const cnpj = document.replace(/[./\s-]/g, '').toUpperCase();
  if (!/^[A-Z0-9]{12}[0-9]{2}$/.test(cnpj)) return null;
  return {...names, cnpj, taxRegime};
}
