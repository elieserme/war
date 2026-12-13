/**
 * The CSV export of a list (GET /{r}/export?format=csv, 04 §1): the filters, search and sort
 * of the screen, every page, downloaded as the API names it.
 */
import { type Query, rawRequest } from '@/api/client';
import { fileNameOf } from '@/api/reports';
import type { paths } from '@/api/openapi';

type ExportPath = Extract<keyof paths, `/v1/${string}/export`>;
type Exportable = ExportPath extends `/v1/${infer R}/export` ? `/${R}` : never;

/** The resources of the generic CRUD, the ones with the export (checked against the API types). */
const EXPORTABLE = new Set<string>([
  '/brands', '/colors', '/contract-templates', '/cost-centers', '/financial-accounts', '/financial-categories',
  '/financial-titles', '/financial-transfers', '/inventory-counts', '/partners', '/payment-methods', '/payment-terms',
  '/product-categories', '/products', '/purchase-orders', '/purchase-receipts', '/roles', '/sales-orders',
  '/service-order-questions', '/service-orders', '/stock/transfers', '/stores', '/units', '/warehouses',
] satisfies Exportable[]);

/** The resource as the API names it: "sales-orders" and "/sales-orders" alike. */
export const normalizeResource = (resource: string) => (resource.startsWith('/') ? resource : `/${resource}`);

export const canExport = (resource: string) => EXPORTABLE.has(normalizeResource(resource));

/** The query of the export: the list's, without the page. */
export function exportQuery(query: Query): Query {
  const { page: _page, size: _size, ...rest } = query;
  return { ...rest, format: 'csv' };
}

export async function downloadExport(resource: string, query: Query) {
  const path = `${normalizeResource(resource)}/export`;
  const response = await rawRequest(path, { query: exportQuery(query) });
  const blob = await response.blob();
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = fileNameOf(response.headers.get('Content-Disposition'), `${normalizeResource(resource).slice(1).replace(/\//g, '-')}.csv`);
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 60_000);
}
