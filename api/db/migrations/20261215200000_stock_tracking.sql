-- Modify "product" table
ALTER TABLE "product" ADD CONSTRAINT "ck_product_tracking" CHECK ((tracking)::text = ANY (ARRAY[('none'::character varying)::text, ('serial'::character varying)::text, ('lot'::character varying)::text])), ADD COLUMN "tracking" character varying(10) NOT NULL DEFAULT 'none';
-- Modify "purchase_receipt_item" table
ALTER TABLE "purchase_receipt_item" ADD COLUMN "lots" jsonb NOT NULL DEFAULT '[]';
-- Modify "sales_order_item" table
ALTER TABLE "sales_order_item" ADD COLUMN "lots" jsonb NOT NULL DEFAULT '[]';
-- Modify "service_order_item" table
ALTER TABLE "service_order_item" ADD COLUMN "lots" jsonb NOT NULL DEFAULT '[]';
-- Modify "stock_transfer_item" table
ALTER TABLE "stock_transfer_item" ADD COLUMN "lots" jsonb NOT NULL DEFAULT '[]';
-- Create "stock_lot" table
CREATE TABLE "stock_lot" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "product_id" uuid NOT NULL,
  "kind" character varying(10) NOT NULL,
  "code" character varying(60) NOT NULL,
  "expiration_date" date NULL,
  "manufacturing_date" date NULL,
  "created_at" timestamptz NOT NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NOT NULL,
  CONSTRAINT "pk_stock_lot" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_stock_lot_product_id" FOREIGN KEY ("tenant_id", "product_id") REFERENCES "product" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_stock_lot_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_stock_lot_kind" CHECK ((kind)::text = ANY (ARRAY[('serial'::character varying)::text, ('lot'::character varying)::text]))
);
-- Create index "ix_stock_lot_code" to table: "stock_lot"
CREATE INDEX "ix_stock_lot_code" ON "stock_lot" ("tenant_id", "code");
-- Create index "ix_stock_lot_expiration_date" to table: "stock_lot"
CREATE INDEX "ix_stock_lot_expiration_date" ON "stock_lot" ("tenant_id", "expiration_date");
-- Create index "uq_stock_lot_product_id_code" to table: "stock_lot"
CREATE UNIQUE INDEX "uq_stock_lot_product_id_code" ON "stock_lot" ("tenant_id", "product_id", "code");
-- Create "stock_lot_balance" table
CREATE TABLE "stock_lot_balance" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "lot_id" uuid NOT NULL,
  "product_id" uuid NOT NULL,
  "warehouse_id" uuid NOT NULL,
  "quantity" numeric(15,4) NOT NULL DEFAULT 0,
  "updated_at" timestamptz NOT NULL,
  CONSTRAINT "pk_stock_lot_balance" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_stock_lot_balance_lot_id" FOREIGN KEY ("tenant_id", "lot_id") REFERENCES "stock_lot" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_stock_lot_balance_product_id" FOREIGN KEY ("tenant_id", "product_id") REFERENCES "product" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_stock_lot_balance_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_stock_lot_balance_warehouse_id" FOREIGN KEY ("tenant_id", "warehouse_id") REFERENCES "warehouse" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION
);
-- Create index "ix_stock_lot_balance_product_id_warehouse_id" to table: "stock_lot_balance"
CREATE INDEX "ix_stock_lot_balance_product_id_warehouse_id" ON "stock_lot_balance" ("tenant_id", "product_id", "warehouse_id");
-- Create index "ix_stock_lot_balance_warehouse_id" to table: "stock_lot_balance"
CREATE INDEX "ix_stock_lot_balance_warehouse_id" ON "stock_lot_balance" ("tenant_id", "warehouse_id");
-- Create index "uq_stock_lot_balance_lot_id_warehouse_id" to table: "stock_lot_balance"
CREATE UNIQUE INDEX "uq_stock_lot_balance_lot_id_warehouse_id" ON "stock_lot_balance" ("tenant_id", "lot_id", "warehouse_id");
-- Create "stock_movement_lot" table
CREATE TABLE "stock_movement_lot" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "movement_id" uuid NOT NULL,
  "lot_id" uuid NOT NULL,
  "quantity" numeric(15,4) NOT NULL,
  CONSTRAINT "pk_stock_movement_lot" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_stock_movement_lot_lot_id" FOREIGN KEY ("tenant_id", "lot_id") REFERENCES "stock_lot" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_stock_movement_lot_movement_id" FOREIGN KEY ("tenant_id", "movement_id") REFERENCES "stock_movement" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_stock_movement_lot_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_stock_movement_lot_quantity" CHECK (quantity > (0)::numeric)
);
-- Create index "ix_stock_movement_lot_lot_id" to table: "stock_movement_lot"
CREATE INDEX "ix_stock_movement_lot_lot_id" ON "stock_movement_lot" ("tenant_id", "lot_id");
-- Create index "ix_stock_movement_lot_movement_id" to table: "stock_movement_lot"
CREATE INDEX "ix_stock_movement_lot_movement_id" ON "stock_movement_lot" ("tenant_id", "movement_id");
