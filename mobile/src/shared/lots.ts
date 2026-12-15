/**
 * Rastreamento por lote ou número de série (04 §6.3) in the app, as the web's api/lots.ts: the lots
 * of a line of the sale or of the service order (typed or read by the camera), the check that they
 * add up to the quantity, the expiration of a lot and the labels of its path from the purchase to
 * the customer.
 */
import type {Schema} from '../api/types';
import {parseDecimal} from './format';

export type Tracking = 'none' | 'serial' | 'lot';
export type LotInput = Schema<'LotInput'>;
export type StockLot = Schema<'StockLot'>;
export type StockLotEvent = Schema<'StockLotEvent'>;
export type StockLotTrace = Schema<'StockLotTrace'>;

/** A lot of a line: the code and the quantity typed (pt-BR text; a serial number is always 1). */
export interface LotLine {
  code: string;
  quantity: string;
}

/** The tracking of a product; a product mirrored before tracking existed has none. */
export const trackingOf = (product: {tracking?: Tracking | null} | null | undefined): Tracking => product?.tracking ?? 'none';

export const isTracked = (tracking: Tracking | null | undefined): tracking is 'serial' | 'lot' => tracking === 'serial' || tracking === 'lot';

const num = (text: string | null | undefined) => Number(parseDecimal(String(text ?? '')) ?? 0) || 0;
const round = (value: number) => Number(value.toPrecision(15));

/** The lots of an item of the API as lines. */
export const lotLines = (lots: {code: string; quantity?: string | null}[] | null | undefined): LotLine[] =>
  (lots ?? []).map((lot) => ({code: lot.code, quantity: String(Number(lot.quantity ?? 1) || 1).replace('.', ',')}));

/** The lots as the API takes them: blank codes left out; a serial number is 1. */
export function lotsBody(lines: LotLine[] | undefined, tracking: Tracking): LotInput[] {
  return (lines ?? [])
    .filter((line) => line.code.trim())
    .map((line) => ({code: line.code.trim(), quantity: tracking === 'serial' ? '1' : (parseDecimal(line.quantity) ?? '1')}));
}

/** How much the lots add to */
export const lotsTotal = (lines: LotLine[] | undefined, tracking: Tracking) =>
  lotsBody(lines, tracking).reduce((total, lot) => round(total + (Number(lot.quantity) || 0)), 0);

/**
 * What is wrong with the lots of a line, or null: none given, a serial number twice, or a sum other
 * than the quantity. A product without tracking has nothing to check.
 */
export function lotsProblem(tracking: Tracking, quantity: string, lines: LotLine[] | undefined): 'missing' | 'repeated' | 'sum' | null {
  if (!isTracked(tracking)) return null;
  const body = lotsBody(lines, tracking);
  if (!body.length) return 'missing';
  const codes = body.map((lot) => lot.code.toUpperCase());
  if (new Set(codes).size !== codes.length) return 'repeated';
  return lotsTotal(lines, tracking) === round(num(quantity)) ? null : 'sum';
}

/**
 * A code typed or read: a serial number goes in once; a lot already there takes one more (or the
 * quantity given), a new one comes with it.
 */
export function addLot(lines: LotLine[] | undefined, code: string, tracking: Tracking, quantity = 1): LotLine[] {
  const list = lines ?? [];
  const clean = code.trim();
  if (!clean) return list;
  const index = list.findIndex((line) => line.code.trim().toUpperCase() === clean.toUpperCase());
  if (index >= 0) {
    if (tracking === 'serial') return list;
    return list.map((line, i) => (i === index ? {...line, quantity: String(round(num(line.quantity) + quantity)).replace('.', ',')} : line));
  }
  return [...list, {code: clean, quantity: tracking === 'serial' ? '1' : String(quantity).replace('.', ',')}];
}

/** "L1 (6), L2 (4)" or "SN1, SN2": the lots of a line in one text */
export function lotsSummary(lines: LotLine[] | undefined, tracking: Tracking): string {
  const body = lotsBody(lines, tracking);
  if (tracking === 'serial') return body.map((lot) => lot.code).join(', ');
  return body.map((lot) => `${lot.code} (${String(Number(lot.quantity)).replace('.', ',')})`).join(', ');
}

/** The quantity of a lot in the store (in all the places without one) */
export function lotQuantityIn(lot: Pick<StockLot, 'quantity' | 'balances'>, storeId: string | null | undefined): number {
  if (!storeId) return Number(lot.quantity) || 0;
  return round(lot.balances.filter((place) => place.storeId === storeId).reduce((sum, place) => sum + (Number(place.quantity) || 0), 0));
}

/** Expired, expiring in 30 days, or fine (null: no expiration) */
export function expirationState(date: string | null | undefined, now = new Date()): 'expired' | 'soon' | 'ok' | null {
  if (!date) return null;
  const [y, m, d] = date.slice(0, 10).split('-').map(Number);
  const day = new Date(y, m - 1, d).getTime();
  const start = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime();
  if (day < start) return 'expired';
  if (day - start <= 30 * 24 * 3600 * 1000) return 'soon';
  return 'ok';
}

/** The document of a movement of a lot */
export const SOURCE_LABEL: Record<string, string> = {
  purchase_receipt: 'Recebimento de compra',
  sales_order: 'Venda',
  service_order: 'Ordem de serviço',
  stock_transfer: 'Transferência',
  inventory_count: 'Inventário',
  manual: 'Movimento manual',
};

/** The partner of a movement of a lot: the supplier of a purchase, the customer of a sale or OS */
export const PARTNER_ROLE: Record<string, string> = {supplier: 'Fornecedor', customer: 'Cliente'};

/**
 * Where the lot is now, by the store of now first: "Loja Centro · DEP01 (3)". Empty when it left
 * the stock.
 */
export function placesOf(lot: Pick<StockLot, 'balances'>, storeId: string | null | undefined) {
  return [...lot.balances]
    .filter((place) => (Number(place.quantity) || 0) !== 0)
    .sort((a, b) => Number(b.storeId === storeId) - Number(a.storeId === storeId) || a.warehouseCode.localeCompare(b.warehouseCode));
}
