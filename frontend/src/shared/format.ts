// Copied from admin/src/format.ts (the same values of the API, the same formatting)
export const LOCALE = 'pt-BR';

/**
 * Formatação pt-BR dos valores da API (01 §5.2): decimais chegam como string com a
 * escala do banco ('1234.50'), datas como '2026-10-24' e instantes em ISO 8601.
 */

const money = new Intl.NumberFormat(LOCALE, { style: 'currency', currency: 'BRL' });
const quantity = new Intl.NumberFormat(LOCALE, { maximumFractionDigits: 4 });
const percent = new Intl.NumberFormat(LOCALE, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const integer = new Intl.NumberFormat(LOCALE, { maximumFractionDigits: 0 });

const empty = (value: unknown) => value === null || value === undefined || value === '';

export const toNumber = (value: unknown): number => {
  if (empty(value)) return 0;
  const number = typeof value === 'number' ? value : Number(value);
  return Number.isFinite(number) ? number : 0;
};

export const formatMoney = (value: unknown): string => (empty(value) ? '—' : money.format(toNumber(value)));

export const formatQuantity = (value: unknown): string => (empty(value) ? '—' : quantity.format(toNumber(value)));

export const formatPercent = (value: unknown): string => (empty(value) ? '—' : `${percent.format(toNumber(value))}%`);

export const formatInteger = (value: unknown): string => (empty(value) ? '—' : integer.format(toNumber(value)));

// A LocalDate ('2026-10-24') is a calendar day: formatted without the time zone
export const formatDate = (value: unknown): string => {
  if (empty(value)) return '—';
  const [year, month, day] = String(value).slice(0, 10).split('-');
  return day ? `${day}/${month}/${year}` : String(value);
};

export const formatDateTime = (value: unknown): string =>
  empty(value) ? '—' : new Date(String(value)).toLocaleString(LOCALE, { dateStyle: 'short', timeStyle: 'short' });

export const formatBoolean = (value: unknown): string => (empty(value) ? '—' : value ? 'Sim' : 'Não');

/**
 * Today in the browser's zone, as a LocalDate; with days, that many days from today. Never
 * toISOString(): it is the day in UTC, already tomorrow in Brazil from 21:00.
 */
export const today = (days = 0): string => {
  const now = new Date();
  now.setDate(now.getDate() + days);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
};

/** A decimal typed in pt-BR ('1.234,5') as the API takes it ('1234.5'); null when not a number. */
export const parseDecimal = (text: string): string | null => {
  const clean = text.trim().replace(/\s|R\$|%/g, '');
  if (!clean) return null;
  const normalized = clean.includes(',') ? clean.replace(/\./g, '').replace(',', '.') : clean;
  return /^-?\d*\.?\d*$/.test(normalized) && normalized !== '-' && normalized !== '.' ? normalized : null;
};

/** A decimal of the API ('1234.50') as typed in pt-BR ('1234,50'). */
export const decimalText = (value: unknown): string => (empty(value) ? '' : String(value).replace('.', ','));

/** An instant of the API as the value of a datetime-local input, in the browser's zone. */
export const instantInput = (value: unknown): string => {
  if (empty(value)) return '';
  const date = new Date(String(value));
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
};

export const formatPhone = (value: unknown): string => {
  const digits = String(value ?? '').replace(/\D/g, '');
  if (digits.length === 11) return `(${digits.slice(0, 2)}) ${digits.slice(2, 7)}-${digits.slice(7)}`;
  if (digits.length === 10) return `(${digits.slice(0, 2)}) ${digits.slice(2, 6)}-${digits.slice(6)}`;
  return digits || '—';
};

export const formatCep = (value: unknown): string => {
  const digits = String(value ?? '').replace(/\D/g, '');
  return digits.length === 8 ? `${digits.slice(0, 5)}-${digits.slice(5)}` : digits || '—';
};

export const formatCpf = (value: unknown): string => {
  const digits = String(value ?? '').replace(/\D/g, '');
  return digits.length === 11
    ? `${digits.slice(0, 3)}.${digits.slice(3, 6)}.${digits.slice(6, 9)}-${digits.slice(9)}`
    : digits || '—';
};
