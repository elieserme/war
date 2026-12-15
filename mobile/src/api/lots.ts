/**
 * The lots and serial numbers in the stock (04 §6.3): where they are (GET /stock/lots, the first
 * to expire first) and the path of one from the purchase to the customer
 * (GET /stock/lots/{id}/trace). With connection only: the lots are not in the sync (13 §2).
 */
import {useInfiniteQuery, useQuery} from '@tanstack/react-query';

import {api} from './client';
import type {StockLot, StockLotTrace} from '../shared/lots';

const PAGE = 20;

/** The lots of the product with stock in the store, for the line of a sale or of a service order */
export function useAvailableLots(productId: string | null | undefined, storeId: string | null | undefined, enabled = true) {
  return useQuery({
    queryKey: ['stock-lots', 'available', productId, storeId],
    enabled: enabled && !!productId,
    retry: false,
    queryFn: () => api.get<StockLot[]>('/stock/lots', {productId, storeId, inStock: true, size: 100}),
  });
}

/** The lots of a product still in the stock, anywhere (the detail of the product) */
export function useProductLots(productId: string, enabled: boolean) {
  return useQuery({
    queryKey: ['stock-lots', 'product', productId],
    meta: {persist: true},
    enabled,
    queryFn: () => api.get<StockLot[]>('/stock/lots', {productId, inStock: true, size: 50}),
  });
}

/** Lots and serial numbers by the code or by the product, page by page */
export function useLots(q: string, inStock: boolean) {
  return useInfiniteQuery({
    queryKey: ['stock-lots', 'search', q, inStock],
    initialPageParam: 0,
    queryFn: ({pageParam}) => api.page<StockLot>('/stock/lots', {q, inStock: inStock || null, page: pageParam, size: PAGE}),
    getNextPageParam: (last, pages) => (pages.length * PAGE < last.total ? pages.length : undefined),
  });
}

/** The lots with exactly this code (a serial number read by the camera); [] when none */
export const lotsByCode = (code: string) => api.get<StockLot[]>('/stock/lots', {code: code.trim(), size: 20});

export function useLotTrace(id: string) {
  return useQuery({
    queryKey: ['stock-lots', 'trace', id],
    meta: {persist: true},
    queryFn: () => api.get<StockLotTrace>(`/stock/lots/${id}/trace`),
  });
}
