-- Create index "ix_audit_record_sync_delete" to table: "audit_record"
CREATE INDEX "ix_audit_record_sync_delete" ON "audit_record" ("tenant_id", "revision_id") WHERE (rev_type = 2);
-- Create index "ix_partner_sync" to table: "partner"
CREATE INDEX "ix_partner_sync" ON "partner" ("tenant_id", "updated_at", "id");
-- Create index "ix_product_sync" to table: "product"
CREATE INDEX "ix_product_sync" ON "product" ("tenant_id", "updated_at", "id");
-- Modify "sales_order" table
ALTER TABLE "sales_order" DROP CONSTRAINT "ck_sales_order_channel", ADD CONSTRAINT "ck_sales_order_channel" CHECK ((channel)::text = ANY (ARRAY[('counter'::character varying)::text, ('pos'::character varying)::text, ('mobile'::character varying)::text, ('phone'::character varying)::text, ('online'::character varying)::text, ('field'::character varying)::text, ('desktop'::character varying)::text])), ADD COLUMN "offline_at" timestamptz NULL, ADD COLUMN "stock_review" boolean NOT NULL DEFAULT false;
-- Create index "ix_sales_order_sync" to table: "sales_order"
CREATE INDEX "ix_sales_order_sync" ON "sales_order" ("tenant_id", "updated_at", "id");
-- Modify "service_order" table
ALTER TABLE "service_order" ADD COLUMN "offline_at" timestamptz NULL;
-- Create index "ix_service_order_sync" to table: "service_order"
CREATE INDEX "ix_service_order_sync" ON "service_order" ("tenant_id", "updated_at", "id");
-- Create index "ix_stock_balance_sync" to table: "stock_balance"
CREATE INDEX "ix_stock_balance_sync" ON "stock_balance" ("tenant_id", "updated_at", "id");
