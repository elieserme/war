/**
 * The data of the stock journey (07 §8): the products, a code read by the scanner, the balances
 * and the last movements. The detail queries are kept on the device (persist: true in App.tsx),
 * so a product already seen opens offline, read only.
 */
import {queryOptions, useInfiniteQuery, useQuery} from '@tanstack/react-query';

import {api} from './client';
import type {Product, ProductImage, StockBalance, StockMovement} from './types';
import {toNumber} from '../shared/format';

const PAGE = 20;

export type ProductKind = 'product' | 'service';

/** The products of a search, page by page (the FlatList asks for the next one at the end). */
export function useProducts(q: string, kind: ProductKind, companyId: string | undefined) {
  return useInfiniteQuery({
    queryKey: ['products', companyId, kind, q],
    enabled: !!companyId,
    initialPageParam: 0,
    queryFn: ({pageParam}) => api.page<Product>('/products', {q, kind, active: true, page: pageParam, size: PAGE, sort: 'name,asc'}),
    getNextPageParam: (last, pages) => (pages.length * PAGE < last.total ? pages.length : undefined),
  });
}

/**
 * The available quantity (physical − reserved) of each product in the store: one call per page of
 * cards (productId repeats, up to 100; 04 §6).
 */
export function availabilityQuery(productIds: string[], storeId: string | null, enabled: boolean) {
  return queryOptions({
    queryKey: ['availability', storeId, productIds],
    enabled: enabled && productIds.length > 0,
    queryFn: async () => availableByProduct(await api.get<StockBalance[]>('/stock/balances', {productId: productIds, storeId, size: 200})),
  });
}

/** The sum of the available quantity of the rows, by product. */
export function availableByProduct(rows: Pick<StockBalance, 'productId' | 'available'>[]): Record<string, number> {
  const sums: Record<string, number> = {};
  for (const row of rows) sums[row.productId] = (sums[row.productId] ?? 0) + toNumber(row.available);
  return sums;
}

/** The product of a barcode or SKU; null when there is none (404). */
export async function lookupProduct(code: string): Promise<Product | null> {
  try {
    return await api.get<Product>('/products/lookup', {code: code.trim()});
  } catch (error) {
    if ((error as {status?: number}).status === 404) return null;
    throw error;
  }
}

const persist = {persist: true};

export function useProduct(id: string) {
  return useQuery({queryKey: ['product', id], meta: persist, queryFn: () => api.get<Product>(`/products/${id}`)});
}

export function useProductImages(id: string) {
  return useQuery({queryKey: ['product', id, 'images'], meta: persist, queryFn: () => api.get<ProductImage[]>(`/products/${id}/images`)});
}

export function useProductStock(id: string, enabled: boolean) {
  return useQuery({
    queryKey: ['product', id, 'stock'],
    meta: persist,
    enabled,
    queryFn: () => api.get<StockBalance[]>(`/products/${id}/stock`),
  });
}

export function useProductMovements(id: string, enabled: boolean) {
  return useQuery({
    queryKey: ['product', id, 'movements'],
    meta: persist,
    enabled,
    queryFn: () => api.get<StockMovement[]>(`/products/${id}/movements`, {size: 10}),
  });
}
