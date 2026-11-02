/**
 * Lists of the public pages, which have no token for GET /enums: the UFs and the tax regimes
 * (the same values and labels of api/internal/util/enums.go).
 */
import type { TaxRegime } from '@/api/types';

export const STATES = [
  'AC', 'AL', 'AM', 'AP', 'BA', 'CE', 'DF', 'ES', 'GO', 'MA', 'MG', 'MS', 'MT', 'PA',
  'PB', 'PE', 'PI', 'PR', 'RJ', 'RN', 'RO', 'RR', 'RS', 'SC', 'SE', 'SP', 'TO',
] as const;

export const TAX_REGIMES: { value: TaxRegime; label: string }[] = [
  { value: 'mei', label: 'MEI' },
  { value: 'simples_nacional', label: 'Simples Nacional' },
  { value: 'simples_excesso', label: 'Simples Nacional (excesso de sublimite)' },
  { value: 'lucro_presumido', label: 'Lucro presumido' },
  { value: 'lucro_real', label: 'Lucro real' },
];
