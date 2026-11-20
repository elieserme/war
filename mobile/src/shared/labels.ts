/** Labels of codes that come without one (the system roles of the seed, api/internal/auth/catalog). */
const ROLES: Record<string, string> = {
  owner: 'Proprietário',
  admin: 'Administrador',
  manager: 'Gerente',
  seller: 'Vendedor',
  technician: 'Técnico',
  stock_keeper: 'Estoquista',
  finance: 'Financeiro',
};

/** The label of a role: a custom role of the company (no label here) shows its code. */
export const roleLabel = (role: string): string => ROLES[role] ?? role;

/** 00.000.000/0000-00 */
export function formatCnpj(value: string | null | undefined): string {
  const digits = (value ?? '').replace(/\D/g, '');
  if (digits.length !== 14) return value ?? '';
  return `${digits.slice(0, 2)}.${digits.slice(2, 5)}.${digits.slice(5, 8)}/${digits.slice(8, 12)}-${digits.slice(12)}`;
}

/** The initials of a name, for an avatar without a photo. */
export function initials(name: string | null | undefined): string {
  const words = (name ?? '').trim().split(/\s+/).filter(Boolean);
  if (!words.length) return '?';
  const first = words[0][0] ?? '';
  const last = words.length > 1 ? words[words.length - 1][0] ?? '' : '';
  return (first + last).toUpperCase();
}
