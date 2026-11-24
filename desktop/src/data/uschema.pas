{ The migrations of the local database (docs/12 §7), in order: the app applies those past the
  schema_version of meta, each in a transaction. A migration is never changed once released; a
  change is a new one at the end. }
unit uSchema;

{$mode objfpc}{$H+}

interface

const
  Migrations: array[0..1] of string = (
    // 1: the state of the sync and the queue of what goes up (the mirrored tables come with the sync, F12.4)
    'CREATE TABLE sync_state (' +
    '  entity TEXT PRIMARY KEY,' +
    '  cursor TEXT,' +
    '  synced_at TEXT' +
    ');' +
    'CREATE TABLE outbox (' +
    '  id TEXT PRIMARY KEY,' +
    '  kind TEXT NOT NULL,' +
    '  entity_id TEXT NOT NULL,' +
    '  body TEXT NOT NULL,' +
    '  status TEXT NOT NULL DEFAULT ''pending'' CHECK (status IN (''pending'', ''sent'', ''conflict'')),' +
    '  attempts INTEGER NOT NULL DEFAULT 0,' +
    '  next_try_at TEXT,' +
    '  error TEXT,' +
    '  created_at TEXT NOT NULL,' +
    '  sent_at TEXT' +
    ');' +
    'CREATE INDEX ix_outbox_status ON outbox (status, created_at);',
    // 2: the tables the sync mirrors (docs/12 §7): the columns the screens filter and sort by, and
    // the record as the API answers it (json). The children (items, payments, equipments) are in the json
    'CREATE TABLE store (id TEXT PRIMARY KEY, name TEXT, json TEXT NOT NULL);' +
    'CREATE TABLE warehouse (id TEXT PRIMARY KEY, store_id TEXT, code TEXT, name TEXT, is_default INTEGER, active INTEGER, json TEXT NOT NULL);' +
    'CREATE TABLE category (id TEXT PRIMARY KEY, parent_id TEXT, name TEXT, active INTEGER, json TEXT NOT NULL);' +
    'CREATE TABLE unit (id TEXT PRIMARY KEY, code TEXT, json TEXT NOT NULL);' +
    'CREATE TABLE brand (id TEXT PRIMARY KEY, name TEXT, json TEXT NOT NULL);' +
    'CREATE TABLE payment_method (id TEXT PRIMARY KEY, name TEXT, kind TEXT, available_in_pos INTEGER, active INTEGER, json TEXT NOT NULL);' +
    'CREATE TABLE payment_term (id TEXT PRIMARY KEY, name TEXT, active INTEGER, json TEXT NOT NULL);' +
    'CREATE TABLE product (id TEXT PRIMARY KEY, kind TEXT, sku TEXT, barcode TEXT, name TEXT, category_id TEXT, sale_price TEXT, active INTEGER, json TEXT NOT NULL);' +
    'CREATE TABLE stock_balance (id TEXT PRIMARY KEY, product_id TEXT, warehouse_id TEXT, store_id TEXT, quantity TEXT, available TEXT, json TEXT NOT NULL);' +
    'CREATE TABLE partner (id TEXT PRIMARY KEY, document TEXT, name TEXT, active INTEGER, json TEXT NOT NULL);' +
    'CREATE TABLE cash_session (id TEXT PRIMARY KEY, store_id TEXT, operator_id TEXT, status TEXT, json TEXT NOT NULL);' +
    'CREATE TABLE sales_order (id TEXT PRIMARY KEY, code TEXT, status TEXT, store_id TEXT, customer_id TEXT, issue_date TEXT, total TEXT, stock_review INTEGER, json TEXT NOT NULL);' +
    'CREATE TABLE service_order (id TEXT PRIMARY KEY, code TEXT, status TEXT, store_id TEXT, customer_id TEXT, opened_at TEXT, json TEXT NOT NULL);' +
    'CREATE INDEX ix_product_sku ON product (sku);' +
    'CREATE INDEX ix_product_barcode ON product (barcode);' +
    'CREATE INDEX ix_product_name ON product (name);' +
    'CREATE INDEX ix_stock_balance_product ON stock_balance (product_id, warehouse_id);' +
    'CREATE INDEX ix_partner_document ON partner (document);' +
    'CREATE INDEX ix_sales_order_issue ON sales_order (store_id, issue_date);' +
    'CREATE INDEX ix_service_order_status ON service_order (store_id, status);'
  );

implementation

end.
