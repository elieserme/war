/**
 * Rastreamento por lote ou número de série (04 §6.3): the lots of the items of the documents,
 * where each lot is (/stock/lots) and its path from the purchase to the customer
 * (/stock/lots/{id}/trace).
 */
import { useQuery } from '@tanstack/react-query';
import { useAuth } from '@/auth/auth-context';
import { STALE } from '@/providers/query-provider';
import { parseDecimal } from '@/shared/format';
import { api } from './client';
import type { Schema } from './types';

export type Tracking = 'none' | 'serial' | 'lot';
export type LotInput = Schema<'LotInput'> & { lotId?: string | null; batchCode?: string | null };
export type StockLot = Schema<'StockLot'> & { batchCode?: string | null };
export type StockLotEvent = Schema<'StockLotEvent'>;
export type StockLotTrace = Omit<Schema<'StockLotTrace'>, 'lot'> & { lot: StockLot };

export const TRACKING: Record<Tracking, string> = { none: 'Sem rastreamento', serial: 'Número de série', lot: 'Lote e validade' };
export const TRACKING_HINT: Record<Tracking, string> = {
  none: 'O estoque conta só a quantidade.',
  serial: 'Cada unidade tem o seu número de série, informado na entrada e na saída.',
  lot: 'Cada entrada informa o lote e a validade; cada saída, de que lote sai.',
};

/** A lot of a line as typed in a form: the quantity in pt-BR text. */
export interface LotLine {
  lotId?: string;
  batchCode?: string;
  code: string;
  quantity: string;
  expirationDate: string;
  manufacturingDate: string;
}

export const emptyLot = (): LotLine => ({ code: '', quantity: '', expirationDate: '', manufacturingDate: '' });

const num = (text: string | null | undefined) => Number(text ?? 0) || 0;

/** The lots of an item of the API as typed lines. */
export function lotLines(lots: LotInput[] | null | undefined): LotLine[] {
  return (lots ?? []).map((lot) => ({
    code: lot.code,
    ...(lot.lotId && { lotId: lot.lotId }),
    ...(lot.batchCode ? { batchCode: lot.batchCode } : {}),
    quantity: lot.quantity ? String(Number(lot.quantity)).replace('.', ',') : '1',
    expirationDate: lot.expirationDate ?? '',
    manufacturingDate: lot.manufacturingDate ?? '',
  }));
}

/** The lots typed, as the API takes them: blank codes left out, a blank quantity is 1. */
export function lotsBody(lines: LotLine[] | undefined, tracking: Tracking = 'lot'): LotInput[] {
  return (lines ?? [])
    .filter((line) => line.code.trim())
    .map((line) => ({
      code: line.code.trim(),
      ...(line.lotId && { lotId: line.lotId }),
      ...(line.batchCode?.trim() ? { batchCode: line.batchCode.trim() } : {}),
      quantity: tracking === 'serial' ? '1' : (parseDecimal(line.quantity) ?? '1'),
      expirationDate: line.expirationDate || null,
      manufacturingDate: line.manufacturingDate || null,
    }));
}

/** How much the lots add to. */
export const lotsTotal = (lines: LotLine[] | undefined, tracking: Tracking = 'lot') =>
  lotsBody(lines, tracking).reduce((total, lot) => Number((total + num(lot.quantity)).toPrecision(15)), 0);

/** The lots add exactly to the quantity of the line. */
export const lotsMatch = (lines: LotLine[] | undefined, quantity: string, tracking: Tracking = 'lot') =>
  lotsTotal(lines, tracking) === num(parseDecimal(quantity));

/** "L1 (6), L2 (4)" or "SN1, SN2": the lots of a line in one text. */
export function lotsSummary(lots: { code: string; quantity?: string | null }[] | undefined, tracking: Tracking = 'lot'): string {
  if (!lots?.length) return '';
  if (tracking === 'serial') return lots.map((lot) => lot.code).join(', ');
  return lots.map((lot) => `${lot.code} (${String(Number(parseDecimal(String(lot.quantity ?? '1')) ?? 1)).replace('.', ',')})`).join(', ');
}

/** Serial numbers typed or scanned one per line (or separated by commas), without repeats. */
export function serialsOf(text: string): string[] {
  return [...new Set(text.split(/[\n,;]+/).map((part) => part.trim()).filter(Boolean))];
}

/** The tracking of a product (the items of the documents carry only its id). */
export function useProductTracking(productId: string | null | undefined): Tracking {
  const { company } = useAuth();
  const query = useQuery({
    queryKey: ['products', company?.id, 'tracking', productId],
    queryFn: ({ signal }) => api.get<{ tracking?: Tracking | null }>(`/products/${productId}`, undefined, { signal }),
    enabled: !!productId,
    staleTime: STALE.register,
  });
  return (query.data?.tracking ?? 'none') as Tracking;
}

/** The lots of the product with stock in the warehouse, the first to expire first. */
export function useAvailableLots(productId: string | null | undefined, warehouseId: string | null | undefined, enabled = true) {
  const { company } = useAuth();
  return useQuery({
    queryKey: ['stock/lots', company?.id, 'available', productId, warehouseId],
    queryFn: ({ signal }) =>
      api.get<StockLot[]>('/stock/lots', { productId: productId ?? '', ...(warehouseId ? { warehouseId } : {}), inStock: true, size: 200 }, { signal }),
    enabled: enabled && !!productId,
  });
}

/** The quantity of the lot in the warehouse (all of it without one). */
export function lotQuantityIn(lot: StockLot, warehouseId: string | null | undefined): number {
  if (!warehouseId) return num(lot.quantity);
  return num(lot.balances.find((balance) => balance.warehouseId === warehouseId)?.quantity);
}

export function useStockLot(id: string | undefined) {
  const { company } = useAuth();
  return useQuery({
    queryKey: ['stock/lots', company?.id, 'trace', id],
    queryFn: ({ signal }) => api.get<StockLotTrace>(`/stock/lots/${id}/trace`, undefined, { signal }),
    enabled: !!id,
  });
}

/** Expired, expiring in 30 days, or fine. */
export function expirationState(date: string | null | undefined, now = new Date()): 'expired' | 'soon' | 'ok' | null {
  if (!date) return null;
  const [y, m, d] = date.split('-').map(Number);
  const day = new Date(y, m - 1, d).getTime();
  const start = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime();
  if (day < start) return 'expired';
  if (day - start <= 30 * 24 * 3600 * 1000) return 'soon';
  return 'ok';
}

/** The partner of a movement of a lot: the supplier of a purchase, the customer of a sale or OS. */
export const PARTNER_ROLE: Record<string, string> = { supplier: 'Fornecedor', customer: 'Cliente' };

/** The page of the document of a movement of a lot, when the web has one. */
export function documentPath(sourceType: string | null | undefined, sourceId: string | null | undefined): string | null {
  if (!sourceId) return null;
  switch (sourceType) {
    case 'purchase_receipt':
      return `/purchasing/receipts/${sourceId}`;
    case 'sales_order':
      return `/sales/orders/${sourceId}`;
    case 'service_order':
      return `/service-orders/${sourceId}`;
    case 'stock_transfer':
      return `/inventory/transfers/${sourceId}`;
    case 'inventory_count':
      return `/inventory/counts/${sourceId}`;
  }
  return null;
}
