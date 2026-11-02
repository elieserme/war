// Copied from admin/src/shared/documents.ts: keep the two (and api/internal/core/documents.go) together.
/**
 * CNPJ numérico ou alfanumérico (a partir de julho de 2026, 01 §5.3): 12 caracteres
 * [0-9A-Z] e 2 dígitos verificadores, cada caractere valendo o código ASCII − 48 no
 * cálculo módulo 11. Mesma regra de api/internal/core/documents.go (IsValidCNPJ).
 */

// 12.ABC.345/01DE-35 -> 12ABC34501DE35
export const normalizeCnpj = (cnpj: string): string => cnpj.replace(/[^0-9A-Za-z]/g, '').toUpperCase();

export function isValidCnpj(cnpj: string): boolean {
  if (!/^[0-9A-Z]{12}[0-9]{2}$/.test(cnpj) || new Set(cnpj).size === 1) {
    return false;
  }
  return checkDigit(cnpj, 12) === cnpj.charCodeAt(12) - 48 && checkDigit(cnpj, 13) === cnpj.charCodeAt(13) - 48;
}

function checkDigit(cnpj: string, length: number): number {
  let sum = 0;
  let weight = length - 7;
  for (let i = 0; i < length; i++) {
    sum += (cnpj.charCodeAt(i) - 48) * weight;
    weight = weight === 2 ? 9 : weight - 1;
  }
  const rest = sum % 11;
  return rest < 2 ? 0 : 11 - rest;
}

// 12ABC34501DE35 -> 12.ABC.345/01DE-35; anything else is returned as it is
export function formatCnpj(cnpj: string | null | undefined): string {
  if (!cnpj) return '';
  const value = normalizeCnpj(cnpj);
  return value.length === 14
    ? `${value.slice(0, 2)}.${value.slice(2, 5)}.${value.slice(5, 8)}/${value.slice(8, 12)}-${value.slice(12)}`
    : cnpj;
}

// Same rule as api/internal/core/documents.go (IsValidCPF): 11 digits, not all the same
export function isValidCpf(cpf: string): boolean {
  if (!/^\d{11}$/.test(cpf) || new Set(cpf).size === 1) return false;
  const digit = (length: number) => {
    let sum = 0;
    for (let i = 0; i < length; i++) sum += Number(cpf[i]) * (length + 1 - i);
    const rest = (sum * 10) % 11;
    return rest === 10 ? 0 : rest;
  };
  return digit(9) === Number(cpf[9]) && digit(10) === Number(cpf[10]);
}
