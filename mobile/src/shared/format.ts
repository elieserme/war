/**
 * pt-BR formatting of the values of the API, as the web's src/shared/format.ts (01 §5.2): decimals
 * come as strings with the scale of the database ('1234.50'), instants in ISO 8601.
 */
export const LOCALE = 'pt-BR';

const money = new Intl.NumberFormat(LOCALE, {style: 'currency', currency: 'BRL'});
const quantity = new Intl.NumberFormat(LOCALE, {maximumFractionDigits: 4});

const empty = (value: unknown) => value === null || value === undefined || value === '';

export const toNumber = (value: unknown): number => {
  if (empty(value)) return 0;
  const number = typeof value === 'number' ? value : Number(value);
  return Number.isFinite(number) ? number : 0;
};

export const formatMoney = (value: unknown): string => (empty(value) ? '—' : money.format(toNumber(value)));

export const formatQuantity = (value: unknown): string => (empty(value) ? '—' : quantity.format(toNumber(value)));

const pad = (n: number) => String(n).padStart(2, '0');

export const formatDateTime = (value: unknown): string => {
  if (empty(value)) return '—';
  const date = new Date(String(value));
  return `${pad(date.getDate())}/${pad(date.getMonth() + 1)}/${date.getFullYear()} ${pad(date.getHours())}:${pad(date.getMinutes())}`;
};

/** The hour of a moment (the "dados de HH:MM" of the offline cache, 07 §8). */
export const formatTime = (time: number): string => {
  const date = new Date(time);
  return `${pad(date.getHours())}:${pad(date.getMinutes())}`;
};

/** The price a sale uses now: the promotional one inside its period (the web's currentPrice). */
export function currentPrice(
  product: {salePrice: string; promoPrice?: string | null; promoStartsAt?: string | null; promoEndsAt?: string | null},
  now = new Date(),
): {price: string; promo: boolean} {
  const inPromo =
    !!product.promoPrice &&
    (!product.promoStartsAt || new Date(product.promoStartsAt) <= now) &&
    (!product.promoEndsAt || new Date(product.promoEndsAt) >= now);
  return inPromo ? {price: product.promoPrice as string, promo: true} : {price: product.salePrice, promo: false};
}

/** The reasons of a stock movement, as the web's MOVEMENT_REASON. */
export const MOVEMENT_REASON: Record<string, string> = {
  initial: 'Saldo inicial',
  purchase: 'Compra',
  sale: 'Venda',
  sale_return: 'Devolução de venda',
  service_order: 'Ordem de serviço',
  service_order_return: 'Devolução de OS',
  adjustment: 'Ajuste',
  transfer_in: 'Transferência (entrada)',
  transfer_out: 'Transferência (saída)',
  inventory: 'Inventário',
  loss: 'Perda',
  internal_use: 'Uso interno',
  reversal: 'Estorno',
};

/** A decimal typed in pt-BR ('1.234,5') as the API takes it ('1234.5'); null when not a number. */
export const parseDecimal = (text: string): string | null => {
  const clean = text.trim().split(' ').join('').replace('R$', '').replace('%', '');
  if (!clean) return null;
  const normalized = clean.includes(',') ? clean.split('.').join('').replace(',', '.') : clean;
  return /^-?[0-9]*[.]?[0-9]*$/.test(normalized) && normalized !== '-' && normalized !== '.' ? normalized : null;
};

/** A decimal of the API ('1234.50') as typed in pt-BR ('1234,50'). */
export const decimalText = (value: unknown): string => (empty(value) ? '' : String(value).replace('.', ','));

// --- Money in cents: the app computes like the API (the web's api/sales.ts), the server decides ---

/** '12.34' or '12,34' → 1234; '' → 0. */
export function cents(value: string | number | null | undefined): number {
  if (value === null || value === undefined || value === '') return 0;
  const number = typeof value === 'number' ? value : Number(String(value).replace(',', '.'));
  // toPrecision: 1.005 * 100 is 100.49999999999999 in floats
  return Number.isFinite(number) ? Math.round(Number((number * 100).toPrecision(15))) : 0;
}

/** 1234 → '12.34' (the decimal of the API). */
export const fromCents = (value: number): string => (value / 100).toFixed(2);

const digits = (value: unknown) => String(value ?? '').replace(/[^0-9]/g, '');

/** A CPF (11 digits) or a CNPJ (14) with its punctuation; otherwise as it is. */
export const formatDocument = (value: unknown): string => {
  const d = digits(value);
  if (d.length === 11) return `${d.slice(0, 3)}.${d.slice(3, 6)}.${d.slice(6, 9)}-${d.slice(9)}`;
  if (d.length === 14) return `${d.slice(0, 2)}.${d.slice(2, 5)}.${d.slice(5, 8)}/${d.slice(8, 12)}-${d.slice(12)}`;
  return d || '—';
};

export const formatPhone = (value: unknown): string => {
  const d = digits(value);
  if (d.length === 11) return `(${d.slice(0, 2)}) ${d.slice(2, 7)}-${d.slice(7)}`;
  if (d.length === 10) return `(${d.slice(0, 2)}) ${d.slice(2, 6)}-${d.slice(6)}`;
  return d || '—';
};

/** Today plus some days, as a LocalDate ('2026-11-20'). */
export const addDays = (days: number, from = new Date()): string => {
  const date = new Date(from.getFullYear(), from.getMonth(), from.getDate() + days);
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
};

export const formatDate = (value: unknown): string => {
  if (empty(value)) return '—';
  const [year, month, day] = String(value).slice(0, 10).split('-');
  return day ? `${day}/${month}/${year}` : String(value);
};

/** A day typed as dd/mm/aaaa as a LocalDate ('2026-11-20'); null when it is not a real day. */
export const parseDateText = (text: string): string | null => {
  const match = /^([0-9]{2})[/]([0-9]{2})[/]([0-9]{4})$/.exec(text.trim());
  if (!match) return null;
  const [, day, month, year] = match;
  const date = new Date(Number(year), Number(month) - 1, Number(day));
  return date.getDate() === Number(day) && date.getMonth() === Number(month) - 1 ? `${year}-${month}-${day}` : null;
};
