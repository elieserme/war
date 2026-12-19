/**
 * The reports of the API (04 §12.2): GET /reports is the catalog the user can emit (with the
 * filters of each one), GET /reports/{id}?format=json|csv|pdf emits one. The filters live in the
 * URL of /reports/:id; a filter left blank is not sent.
 */
import { useQuery } from '@tanstack/react-query';
import { useAuth } from '@/auth/auth-context';
import { formatDate, formatInteger, formatMoney, formatPercent, formatQuantity } from '@/shared/format';
import { reportDateTime, reportToday } from './report-calendar';
import { api, rawRequest } from './client';
import { SALES_STATUS } from './sales';
import { MOVEMENT_REASON } from './stock';
import type { Schema } from './types';

export type ParamType = Schema<'ReportParam'>['type'];
export type ColumnType = Schema<'ReportColumn'>['type'];

export type ReportParam = Schema<'ReportParam'>;

export type ReportColumn = Schema<'ReportColumn'>;

export type ReportEntry = Schema<'ReportEntry'> & { privateVersions?: boolean };

export type ReportRow = Record<string, unknown> & { group?: string };

export type ReportResult = Schema<'ReportResult'>;

/** The sections of the list of reports, in the order of the catalog. */
export const REPORT_SECTIONS: { title: string; ids: string[] }[] = [
  { title: 'Vendas e serviços', ids: ['sales-item-totals', 'sales', 'sales-orders', 'abc-curve', 'commissions', 'service-orders'] },
  { title: 'Estoque', ids: ['price-list', 'stock-position', 'stock-valuation', 'stock-movements', 'low-stock', 'inventory-count-sheet'] },
  { title: 'Financeiro', ids: ['financial-titles', 'aging', 'cash-flow', 'dre', 'cash-session'] },
];

export function sectionOf(id: string): string {
  return REPORT_SECTIONS.find((section) => section.ids.includes(id))?.title ?? 'Outros';
}

const FINANCIAL_STATUS: Record<string, string> = { open: 'Em aberto', partial: 'Pago em parte', paid: 'Pago', cancelled: 'Cancelado' };

/** The labels of the values of the enum filters: by report and filter, then by filter. */
const VALUE_LABELS: Record<string, Record<string, string>> = {
  'sales-item-totals.groupBy': { none: 'Sem agrupamento', day: 'Dia', month: 'Mês' },
  kind: { product: 'Produtos', service: 'Serviços', all: 'Todos', receivable: 'A receber', payable: 'A pagar' },
  orderBy: { name: 'Nome', sku: 'SKU', category: 'Categoria' },
  reason: MOVEMENT_REASON,
  groupBy: { day: 'Dia', product: 'Produto', category: 'Categoria', seller: 'Vendedor', customer: 'Cliente', payment_method: 'Forma de pagamento' },
  'sales-orders.status': SALES_STATUS as Record<string, string>,
  'financial-titles.status': FINANCIAL_STATUS,
  criterion: { revenue: 'Faturamento', quantity: 'Quantidade', margin: 'Margem' },
  mode: { realized: 'Realizado', projected: 'Previsto' },
};

export function valueLabel(report: string, param: string, value: string): string {
  return VALUE_LABELS[`${report}.${param}`]?.[value] ?? VALUE_LABELS[param]?.[value] ?? value;
}

/** The value of a filter when the URL has none: the catalog default, the month for dates. */
export function defaultOf(param: ReportParam, day = reportToday()): string {
  if (param.defaultValue != null) return param.defaultValue;
  if (param.type === 'month') return day.slice(0, 7);
  if (param.type === 'date' && param.required) return param.name === 'dateFrom' ? day.slice(0, 8) + '01' : day;
  // A DRE asks the month or a period: the month goes by default
  return '';
}

/** The filters of a report: the URL over the defaults. */
export function filtersOf(params: ReportParam[], url: URLSearchParams): Record<string, string> {
  const day = reportToday();
  return Object.fromEntries(params.map((param) => [param.name, url.get(param.name) ?? defaultOf(param, day)]));
}

/** The query of the API: the filters not blank. */
export function reportQuery(values: Record<string, string>): Record<string, string> {
  return Object.fromEntries(Object.entries(values).filter(([, value]) => value !== ''));
}

/** The labels of the required filters left blank. */
export function missingRequired(params: ReportParam[], values: Record<string, string>): string[] {
  return params.filter((param) => param.required && !values[param.name]).map((param) => param.label);
}

/** The URL of the filters: only what differs from the default. */
export function filtersToUrl(params: ReportParam[], values: Record<string, string>): URLSearchParams {
  const url = new URLSearchParams();
  for (const param of params) {
    const value = values[param.name] ?? '';
    if (value !== defaultOf(param)) url.set(param.name, value);
  }
  return url;
}

export function formatCell(type: ColumnType, value: unknown): string {
  switch (type) {
    case 'money':
      return formatMoney(value);
    case 'quantity':
      return formatQuantity(value);
    case 'percent':
      return formatPercent(value);
    case 'integer':
      return formatInteger(value);
    case 'date':
      return formatDate(value);
    case 'datetime':
      return reportDateTime(value);
    default:
      return value == null || value === '' ? '—' : String(value);
  }
}

export const numericColumn = (type: ColumnType) => ['integer', 'quantity', 'money', 'percent'].includes(type);

/** The rows with a heading before each group (rows of a grouped report carry "group"). */
export function withGroups(rows: ReportRow[]): ({ kind: 'group'; title: string } | { kind: 'row'; row: ReportRow })[] {
  const out: ({ kind: 'group'; title: string } | { kind: 'row'; row: ReportRow })[] = [];
  let current: string | undefined;
  for (const row of rows) {
    if (row.group !== undefined && row.group !== current) {
      current = row.group;
      out.push({ kind: 'group', title: String(row.group || '—') });
    }
    out.push({ kind: 'row', row });
  }
  return out;
}

export function useReportCatalog() {
  const { company, user, can } = useAuth();
  return useQuery({
    queryKey: ['reports', company?.id, 'catalog', user?.id, can('reports.sales'), can('products.view_cost')],
    queryFn: ({ signal }) => api.get<ReportEntry[]>('/reports', undefined, { signal }),
    staleTime: 5 * 60_000,
  });
}

/** The name of the file in Content-Disposition (filename="..."). */
export function fileNameOf(disposition: string | null, fallback: string): string {
  const match = disposition?.match(/filename\*?=(?:UTF-8'')?"?([^";]+)"?/i);
  if (!match) return fallback;
  try {
    const decoded = decodeURIComponent(match[1]).replace(/[/\\]/g, '_').trim();
    return decoded || fallback;
  } catch {
    return fallback;
  }
}

/** The report as a file (csv or pdf): downloaded, or the PDF opened in a new tab. */
export async function emitFile(id: string, values: Record<string, string>, format: 'csv' | 'pdf' | 'xlsx', open = false) {
  // The tab is opened now, in the click: a window.open after the await is blocked
  const tab = open ? window.open('', '_blank') : null;
  if (tab) tab.opener = null;
  try {
    const response = await rawRequest(`/reports/${id}`, { query: { ...reportQuery(values), format } });
    const rawBlob = await response.blob();
    const expectedType = format === 'pdf' ? 'application/pdf' : 'text/csv;charset=utf-8';
    const blob = open ? new Blob([rawBlob], { type: expectedType }) : rawBlob;
    const url = URL.createObjectURL(blob);
    if (tab) {
      tab.location.href = url;
    } else {
      const link = document.createElement('a');
      link.href = url;
      link.download = fileNameOf(response.headers.get('Content-Disposition'), `${id}.${format}`);
      document.body.appendChild(link);
      link.click();
      link.remove();
    }
    setTimeout(() => URL.revokeObjectURL(url), 60_000);
  } catch (error) {
    tab?.close();
    throw error;
  }
}
