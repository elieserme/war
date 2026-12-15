/**
 * The data of the stock journey (07 §8): the products, a code read by the scanner, the balances
 * and the last movements. Once the local database has the company (13 §5.4), the products, the
 * codes and the balances come from it, with or without connection; the movements and the images
 * come from the API only (with connection).
 */
import {queryOptions, useInfiniteQuery, useQuery} from '@tanstack/react-query';

import {api, NetworkError} from './client';
import {availability, productBalances, productByCode, searchProducts} from '../db/queries';
import type {Db} from '../db/types';
import {LOCAL, useLocalDb} from '../sync/context';
import {read} from '../sync/mirror';
import type {Product, ProductImage, StockBalance, StockMovement} from './types';
import {toNumber} from '../shared/format';
import {trackingOf, type Tracking} from '../shared/lots';

const PAGE = 20;

export type ProductKind = 'product' | 'service';

/** The products of a search, page by page (the FlatList asks for the next one at the end). */
export function useProducts(q: string, kind: ProductKind, companyId: string | undefined) {
  const db = useLocalDb();
  return useInfiniteQuery({
    queryKey: ['products', companyId, kind, q, db ? LOCAL : 'api'],
    enabled: !!companyId,
    initialPageParam: 0,
    queryFn: ({pageParam}) =>
      db
        ? searchProducts(db, q, kind, pageParam, PAGE)
        : api.page<Product>('/products', {q, kind, active: true, page: pageParam, size: PAGE, sort: 'name'}),
    getNextPageParam: (last, pages) => (pages.length * PAGE < last.total ? pages.length : undefined),
  });
}

/**
 * The available quantity (physical − reserved) of each product in the store: one call per page of
 * cards (productId repeats, up to 100; 04 §6).
 */
export function availabilityQuery(productIds: string[], storeId: string | null, enabled: boolean, db: Db | null = null) {
  return queryOptions({
    queryKey: ['availability', storeId, productIds, db ? LOCAL : 'api'],
    enabled: enabled && productIds.length > 0,
    queryFn: async () =>
      db
        ? availability(db, productIds, storeId)
        : availableByProduct(await api.get<StockBalance[]>('/stock/balances', {productId: productIds, storeId, size: 200})),
  });
}

/** The sum of the available quantity of the rows, by product. */
export function availableByProduct(rows: Pick<StockBalance, 'productId' | 'available'>[]): Record<string, number> {
  const sums: Record<string, number> = {};
  for (const row of rows) sums[row.productId] = (sums[row.productId] ?? 0) + toNumber(row.available);
  return sums;
}

/**
 * The product of a barcode or SKU; null when there is none (404). With the local database, read
 * there first; one made after the last sync is asked to the API, when there is connection.
 */
export async function lookupProduct(code: string, db: Db | null = null): Promise<Product | null> {
  if (db) {
    const local = await productByCode(db, code);
    if (local) return local;
  }
  try {
    return await api.get<Product>('/products/lookup', {code: code.trim()});
  } catch (error) {
    if ((error as {status?: number}).status === 404) return null;
    if (db && error instanceof NetworkError) return null;
    throw error;
  }
}

const persist = {persist: true};

/** Reads the local database, else (a record it does not have) the API */
async function localFirst<T>(db: Db | null, local: (db: Db) => Promise<T | null>, remote: () => Promise<T>): Promise<T> {
  if (db) {
    const found = await local(db);
    if (found !== null) return found;
  }
  return remote();
}

export function useProduct(id: string) {
  const db = useLocalDb();
  return useQuery({
    queryKey: ['product', id, db ? LOCAL : 'api'],
    meta: persist,
    queryFn: () => localFirst(db, (d) => read<Product>(d, 'product', id), () => api.get<Product>(`/products/${id}`)),
  });
}

export function useProductImages(id: string) {
  return useQuery({queryKey: ['product', id, 'images'], meta: persist, queryFn: () => api.get<ProductImage[]>(`/products/${id}/images`)});
}

export function useProductStock(id: string, enabled: boolean) {
  const db = useLocalDb();
  return useQuery({
    queryKey: ['product', id, 'stock', db ? LOCAL : 'api'],
    meta: persist,
    enabled,
    queryFn: () =>
      localFirst(
        db,
        async (d) => ((await read(d, 'product', id)) ? productBalances(d, id) : null),
        () => api.get<StockBalance[]>(`/products/${id}/stock`),
      ),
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

/**
 * The tracking of the products of some lines (the items of a service order carry only the id):
 * from the local database, else from the API (04 §6.3).
 */
export function useTrackings(productIds: string[]) {
  const db = useLocalDb();
  const ids = [...new Set(productIds)].sort();
  return useQuery({
    queryKey: ['product-tracking', ids, db ? LOCAL : 'api'],
    enabled: ids.length > 0,
    meta: persist,
    queryFn: async () => {
      const found: Record<string, Tracking> = {};
      for (const id of ids) {
        const product = await localFirst(db, (d) => read<Product>(d, 'product', id), () => api.get<Product>(`/products/${id}`)).catch(() => null);
        found[id] = trackingOf(product);
      }
      return found;
    },
  });
}
