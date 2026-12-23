/**
 * The schema of the local database (13 §5.2), the same design as the desktop's (12 §7): numbered
 * migrations, applied in order at the opening (PRAGMA user_version is the last one applied).
 *
 * - meta: key and value (the device, its number, the user, the company, the counters of the codes)
 * - sync_state: the cursor of GET /v1/sync/changes and when the last sync ended
 * - the mirrors, one table per entity of the sync with the same name: the columns the screens
 *   filter by and the whole json as the API answered it (a new entity comes in a migration of its
 *   own, which also loads everything again)
 * - outbox: what was made here and waits to go up, in order
 *
 * Money stays as the decimal text of the API; nothing here is a REAL.
 */
import type {Db} from './types';

export const MIGRATIONS: string[] = [
  // 1: meta, the state of the sync and the queue
  `create table meta (key text primary key, value text);
   create table sync_state (id integer primary key check (id = 1), cursor text, synced_at text);
   insert into sync_state (id) values (1);
   create table outbox (
     id text primary key,
     seq integer not null unique,
     kind text not null,
     entity_id text not null,
     method text not null,
     path text not null,
     body text,
     status text not null default 'pending' check (status in ('pending', 'sent', 'conflict')),
     attempts integer not null default 0,
     next_try_at text,
     error text,
     created_at text not null,
     sent_at text
   );
   create index ix_outbox_status on outbox (status, seq);`,
  // 2: the mirrors of the entities of the sync (12 §3.1, 13 §3.2)
  `create table store (id text primary key, name text, json text not null);
   create table warehouse (id text primary key, store_id text, name text, json text not null);
   create table category (id text primary key, name text, json text not null);
   create table unit (id text primary key, code text, json text not null);
   create table brand (id text primary key, name text, json text not null);
   create table payment_method (id text primary key, name text, kind text, active integer, json text not null);
   create table payment_term (id text primary key, name text, active integer, json text not null);
   create table product (id text primary key, name text, sku text, barcode text, category_id text,
     kind text, active integer, search text, json text not null);
   create index ix_product_sku on product (sku);
   create index ix_product_barcode on product (barcode);
   create table stock_balance (id text primary key, product_id text, warehouse_id text, store_id text,
     json text not null);
   create index ix_stock_balance_product on stock_balance (product_id);
   create table partner (id text primary key, name text, document text, mobile text, search text,
     json text not null);
   create table cash_session (id text primary key, store_id text, status text, json text not null);
   create table sales_order (id text primary key, code text, status text, store_id text,
     customer_id text, issue_date text, json text not null);
   create table service_order (id text primary key, code text, status text, store_id text,
     customer_id text, technician_id text, opened_at text, search text, json text not null);`,
  // 3: the questionnaire of the opening of the service orders. The sync loads everything again
  // once (the cursor goes back to the start, the mirrors stay): the app skipped the questions it
  // did not know, and the cursor had passed them. The load from the start brings every delete as
  // well, so nothing is left behind.
  `create table service_order_question (id text primary key, position integer, active integer,
     json text not null);
   update sync_state set cursor = null where id = 1;`,
  // 4: secondary indexes for local mirror filters (catalog, stock balances, orders, cash, outbox)
  `create index if not exists ix_product_category on product (category_id);
   create index if not exists ix_product_active_kind on product (active, kind);
   create index if not exists ix_stock_balance_warehouse_product on stock_balance (warehouse_id, product_id);
   create index if not exists ix_warehouse_store on warehouse (store_id);
   create index if not exists ix_sales_order_store_date on sales_order (store_id, issue_date);
   create index if not exists ix_service_order_store_status on service_order (store_id, status, opened_at);
   create index if not exists ix_service_order_technician on service_order (technician_id, status);
   create index if not exists ix_cash_session_store_status on cash_session (store_id, status);
   create index if not exists ix_outbox_entity on outbox (entity_id, status);`,
  // 5: recover the series maximum without reading every archived XML at checkout.
  `create index ix_sp65_archive_number on meta (
     json_extract(value,'$.note.seriesId'), json_extract(value,'$.note.number')
   ) where key glob 'sp65-doc:*';`,
];

/** Applies the migrations not applied yet, each in its own transaction. */
export async function migrate(db: Db): Promise<number> {
  const row = await db.first<{user_version: number}>('pragma user_version');
  let version = row?.user_version ?? 0;
  while (version < MIGRATIONS.length) {
    const next = version + 1;
    await db.transaction(async (tx) => {
      await tx.exec(MIGRATIONS[next - 1]);
      // pragma takes no parameters
      await tx.exec(`pragma user_version = ${next}`);
    });
    version = next;
  }
  return version;
}

export async function getMeta(db: Db, key: string): Promise<string | null> {
  return (await db.first<{value: string | null}>('select value from meta where key = ?', [key]))?.value ?? null;
}

export async function setMeta(db: Db, key: string, value: string | null): Promise<void> {
  await db.run('insert into meta (key, value) values (?, ?) on conflict (key) do update set value = excluded.value', [
    key,
    value,
  ]);
}
