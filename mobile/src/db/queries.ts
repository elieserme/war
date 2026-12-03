/**
 * What the screens read from the local database (13 §5.4), in the shapes the API answers, so the
 * screens do not care where the data came from: the products of a search, a code read by the
 * scanner, the balances of a product, the customers, the service orders and their questionnaire.
 */
import type {Partner, Product, ServiceOrder, ServiceOrderQuestion, ServiceOrderStatus, StockBalance} from '../api/types';
import {searchText} from '../sync/mirror';
import type {Db, Param} from './types';

export interface Page<T> {
  rows: T[];
  total: number;
}

const parse = <T>(rows: {json: string}[]): T[] => rows.map((row) => JSON.parse(row.json) as T);

/** " and search like ?" for each word of the text */
function words(column: string, q: string): {sql: string; params: Param[]} {
  const terms = searchText(q).split(/\s+/).filter(Boolean);
  return {
    sql: terms.map(() => ` and ${column} like ?`).join(''),
    params: terms.map((term) => `%${term.replace(/[%_]/g, '')}%`),
  };
}

async function paged<T>(
  db: Db,
  from: string,
  params: Param[],
  order: string,
  page: number,
  size: number,
  column = 'json',
): Promise<Page<T>> {
  const total = (await db.first<{n: number}>(`select count(*) as n ${from}`, params))?.n ?? 0;
  const rows = await db.all<{json: string}>(`select ${column} as json ${from} order by ${order} limit ? offset ?`, [
    ...params,
    size,
    page * size,
  ]);
  return {rows: parse<T>(rows), total: Number(total)};
}

/** The active products (or services) of a search by name, SKU or barcode, by name */
export function searchProducts(db: Db, q: string, kind: 'product' | 'service', page: number, size: number): Promise<Page<Product>> {
  const match = words('search', q);
  return paged<Product>(db, `from product where active = 1 and kind = ?${match.sql}`, [kind, ...match.params], 'name collate nocase', page, size);
}

/** The product of a barcode or a SKU read by the scanner (07 §8.2) */
export async function productByCode(db: Db, code: string): Promise<Product | null> {
  const text = code.trim();
  if (!text) return null;
  const row = await db.first<{json: string}>(
    'select json from product where active = 1 and (barcode = ? or sku = ? collate nocase) order by barcode = ? desc limit 1',
    [text, text, text],
  );
  return row ? (JSON.parse(row.json) as Product) : null;
}

interface SyncBalance {
  productId: string;
  warehouseId: string;
  storeId: string;
  quantity: string;
  reserved: string;
  available: string;
  averageCost: string | null;
  lastMovementAt: string | null;
}

/** The available quantity of each product in the store (all the stores without one) */
export async function availability(db: Db, productIds: string[], storeId: string | null): Promise<Record<string, number>> {
  if (!productIds.length) return {};
  const params: Param[] = [...productIds];
  let sql = `select json from stock_balance where product_id in (${productIds.map(() => '?').join(', ')})`;
  if (storeId) {
    sql += ' and store_id = ?';
    params.push(storeId);
  }
  const sums: Record<string, number> = {};
  for (const row of parse<SyncBalance>(await db.all(sql, params))) {
    sums[row.productId] = (sums[row.productId] ?? 0) + Number(row.available);
  }
  return sums;
}

/** The balances of a product by warehouse, as GET /products/{id}/stock answers them */
export async function productBalances(db: Db, productId: string): Promise<StockBalance[]> {
  const product = await db.first<{json: string}>('select json from product where id = ?', [productId]);
  if (!product) return [];
  const {name, sku, minStock} = JSON.parse(product.json) as Product;
  const rows = await db.all<{json: string; warehouse: string | null}>(
    `select b.json, w.json as warehouse from stock_balance b left join warehouse w on w.id = b.warehouse_id
     where b.product_id = ?`,
    [productId],
  );
  return rows.map((row) => {
    const balance = JSON.parse(row.json) as SyncBalance;
    const warehouse = row.warehouse ? (JSON.parse(row.warehouse) as {code: string; name: string}) : {code: '', name: ''};
    return {
      productId,
      name,
      sku,
      minStock: minStock ?? '0.0000',
      storeId: balance.storeId,
      warehouseId: balance.warehouseId,
      warehouseCode: warehouse.code,
      warehouseName: warehouse.name,
      quantity: balance.quantity,
      reserved: balance.reserved,
      available: balance.available,
      averageCost: balance.averageCost,
      lastMovementAt: balance.lastMovementAt ?? '',
    } as StockBalance;
  });
}

/** The active customers of a search by name, document or phone, by name */
export function searchCustomers(db: Db, q: string, page: number, size: number): Promise<Page<Partner>> {
  const match = words('search', q);
  return paged<Partner>(
    db,
    `from partner where coalesce(json_extract(json, '$.active'), 1) = 1${match.sql}`,
    match.params,
    'name collate nocase',
    page,
    size,
  );
}

/** The names of the partners of the ids */
export async function partnerNames(db: Db, ids: string[]): Promise<Map<string, string>> {
  if (!ids.length) return new Map();
  const rows = await db.all<{id: string; name: string}>(
    `select id, name from partner where id in (${ids.map(() => '?').join(', ')})`,
    ids,
  );
  return new Map(rows.map((row) => [row.id, row.name]));
}

export interface LocalOrderFilter {
  statuses: ServiceOrderStatus[];
  q: string;
  /** Only the ones assigned to the user */
  technicianId?: string;
}

/**
 * The service orders kept here (the user's, 13 §3.2), by the promised date and then the newest,
 * as the list of the API; the text matches the code, the equipments and the customer's name
 */
export function listServiceOrders(db: Db, filter: LocalOrderFilter, page: number, size: number): Promise<Page<ServiceOrder>> {
  const params: Param[] = [];
  let where = 'where 1 = 1';
  if (filter.statuses.length) {
    where += ` and o.status in (${filter.statuses.map(() => '?').join(', ')})`;
    params.push(...filter.statuses);
  }
  if (filter.technicianId) {
    where += ' and o.technician_id = ?';
    params.push(filter.technicianId);
  }
  const match = words("(o.search || ' ' || coalesce(p.search, ''))", filter.q);
  return paged<ServiceOrder>(
    db,
    `from service_order o left join partner p on p.id = o.customer_id ${where}${match.sql}`,
    [...params, ...match.params],
    "json_extract(o.json, '$.promisedAt') is null, json_extract(o.json, '$.promisedAt'), json_extract(o.json, '$.number') desc",
    page,
    size,
    'o.json',
  );
}

/** The active questions of the questionnaire of the opening, by position (then id, as the API) */
export async function serviceOrderQuestions(db: Db): Promise<ServiceOrderQuestion[]> {
  return parse<ServiceOrderQuestion>(
    await db.all<{json: string}>('select json from service_order_question where active = 1 order by position, id'),
  );
}
