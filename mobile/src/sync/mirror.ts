/**
 * The mirrors of the local database (13 §5.2): each entity of GET /v1/sync/changes has a table
 * of the same name with the columns the screens filter by and the json as the API answered it.
 * An upsert writes the row whole; a delete removes it. An entity the app does not know (a newer
 * API) is skipped.
 */
import type {Db, Param} from '../db/types';

type Json = Record<string, unknown>;

/** Lowercase without accents: what the local search compares (as the API's search_text) */
export function searchText(...parts: unknown[]): string {
  return parts
    .filter((part) => part !== null && part !== undefined && part !== '')
    .map((part) => String(part))
    .join(' ')
    .normalize('NFD')
    .replace(/[̀-ͯ]/g, '')
    .toLowerCase();
}

const text = (value: unknown): Param => (value === null || value === undefined ? null : String(value));
const flag = (value: unknown): Param => (value === null || value === undefined ? null : value ? 1 : 0);
const integer = (value: unknown): Param => (typeof value === 'number' ? value : null);
const digits = (value: unknown): Param => (typeof value === 'string' ? value.replace(/\D/g, '') || null : null);

interface Mirror {
  /** The columns besides id and json, in order */
  columns: string[];
  values: (row: Json) => Param[];
}

const named: Mirror = {columns: ['name'], values: (r) => [text(r.name)]};

export const MIRRORS: Record<string, Mirror> = {
  store: named,
  warehouse: {columns: ['store_id', 'name'], values: (r) => [text(r.storeId), text(r.name)]},
  category: named,
  unit: {columns: ['code'], values: (r) => [text(r.code)]},
  brand: named,
  payment_method: {
    columns: ['name', 'kind', 'active'],
    values: (r) => [text(r.name), text(r.kind), flag(r.active)],
  },
  payment_term: {columns: ['name', 'active'], values: (r) => [text(r.name), flag(r.active)]},
  product: {
    columns: ['name', 'sku', 'barcode', 'category_id', 'kind', 'active', 'search'],
    values: (r) => [
      text(r.name),
      text(r.sku),
      text(r.barcode),
      text(r.categoryId),
      text(r.kind),
      flag(r.active),
      searchText(r.name, r.sku, r.barcode),
    ],
  },
  // The questionnaire of the opening of the orders, asked by position
  service_order_question: {
    columns: ['position', 'active'],
    values: (r) => [integer(r.position), flag(r.active)],
  },
  stock_balance: {
    columns: ['product_id', 'warehouse_id', 'store_id'],
    values: (r) => [text(r.productId), text(r.warehouseId), text(r.storeId)],
  },
  partner: {
    columns: ['name', 'document', 'mobile', 'search'],
    values: (r) => [
      text(r.name),
      text(r.document),
      text(r.mobile),
      searchText(r.name, r.tradeName, r.document, digits(r.mobile), digits(r.phone)),
    ],
  },
  cash_session: {columns: ['store_id', 'status'], values: (r) => [text(r.storeId), text(r.status)]},
  sales_order: {
    columns: ['code', 'status', 'store_id', 'customer_id', 'issue_date'],
    values: (r) => [text(r.code), text(r.status), text(r.storeId), text(r.customerId), text(r.issueDate)],
  },
  service_order: {
    columns: ['code', 'status', 'store_id', 'customer_id', 'technician_id', 'opened_at', 'search'],
    values: (r) => {
      const equipments = Array.isArray(r.equipments) ? (r.equipments as Json[]) : [];
      return [
        text(r.code),
        text(r.status),
        text(r.storeId),
        text(r.customerId),
        text(r.technicianId),
        text(r.openedAt),
        searchText(r.code, ...equipments.flatMap((e) => [e.serialNumber, e.imei, e.brand, e.model])),
      ];
    },
  },
};

export const ENTITIES = Object.keys(MIRRORS);

export function knows(entity: string): boolean {
  return Object.hasOwn(MIRRORS, entity);
}

/** Writes the row as the API answered it (insert or replace) */
export async function upsert(db: Db, entity: string, row: Json): Promise<void> {
  if (!knows(entity)) return;
  const mirror = MIRRORS[entity];
  const id = String(row.id);
  // Replace any provisional local-* stock_balance row for the same (product, warehouse) when the
  // server's canonical UUID row arrives, preventing permanent double-deduction in availability().
  if (entity === 'stock_balance' && !id.startsWith('local-') && row.productId && row.warehouseId) {
    await db.run('delete from stock_balance where id = ?', [`local-${String(row.productId)}-${String(row.warehouseId)}`]);
  }
  const columns = ['id', ...mirror.columns, 'json'];
  const values: Param[] = [id, ...mirror.values(row), JSON.stringify(row)];
  await db.run(
    `insert or replace into ${entity} (${columns.join(', ')}) values (${columns.map(() => '?').join(', ')})`,
    values,
  );
}

export async function remove(db: Db, entity: string, id: string): Promise<void> {
  if (!knows(entity)) return;
  await db.run(`delete from ${entity} where id = ?`, [id]);
}

/**
 * Empties every mirror (410 sync_reset: everything is loaded again). keepQueued: the records made
 * here that still wait in the queue stay, as the API does not have them yet.
 */
export async function clearMirrors(db: Db, keepQueued = false): Promise<void> {
  const waiting = keepQueued ? " where id not in (select entity_id from outbox where status <> 'sent')" : '';
  for (const entity of ENTITIES) await db.run(`delete from ${entity}${waiting}`);
}

/** A row of a mirror, as the API answered it */
export async function read<T = Json>(db: Db, entity: string, id: string): Promise<T | null> {
  if (!knows(entity)) return null;
  const row = await db.first<{json: string}>(`select json from ${entity} where id = ?`, [id]);
  return row ? (JSON.parse(row.json) as T) : null;
}
