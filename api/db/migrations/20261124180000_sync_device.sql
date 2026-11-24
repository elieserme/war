-- Modify "cash_session" table
ALTER TABLE "cash_session" ADD COLUMN "late_cash" numeric(15,2) NOT NULL DEFAULT 0;
-- Modify "sales_order" table
ALTER TABLE "sales_order" ADD COLUMN "late_entry" boolean NOT NULL DEFAULT false;
-- Create "sync_device" table
CREATE TABLE "sync_device" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "user_id" uuid NOT NULL,
  "number" integer NOT NULL,
  "platform" character varying(10) NOT NULL,
  "name" character varying(100) NULL,
  "app_version" character varying(30) NULL,
  "push_token" character varying(255) NULL,
  "pending" integer NOT NULL DEFAULT 0,
  "last_seen_at" timestamptz NOT NULL,
  "revoked_at" timestamptz NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_sync_device" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_sync_device_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_sync_device_user_id" FOREIGN KEY ("user_id") REFERENCES "custom_user" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_sync_device_pending" CHECK (pending >= 0),
  CONSTRAINT "ck_sync_device_platform" CHECK ((platform)::text = ANY (ARRAY[('ios'::character varying)::text, ('android'::character varying)::text, ('windows'::character varying)::text]))
);
-- Create index "ix_sync_device_user_id" to table: "sync_device"
CREATE INDEX "ix_sync_device_user_id" ON "sync_device" ("tenant_id", "user_id");
-- Create index "uq_sync_device_number" to table: "sync_device"
CREATE UNIQUE INDEX "uq_sync_device_number" ON "sync_device" ("tenant_id", "number");
-- The offline sales and service orders need a permission now (13 §1): the roles that create
-- them keep doing it offline (the desktop)
UPDATE "role" SET "permission_codes" = array_append("permission_codes", 'sales.offline')
WHERE 'sales.create' = ANY ("permission_codes") AND NOT 'sales.offline' = ANY ("permission_codes");
UPDATE "role" SET "permission_codes" = array_append("permission_codes", 'service_orders.offline')
WHERE 'service_orders.create' = ANY ("permission_codes") AND NOT 'service_orders.offline' = ANY ("permission_codes");
