-- Create "service_order_payment" table
CREATE TABLE "service_order_payment" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "service_order_id" uuid NOT NULL,
  "payment_method_id" uuid NOT NULL,
  "amount" numeric(15,2) NOT NULL,
  "installments" smallint NOT NULL DEFAULT 1,
  "received_amount" numeric(15,2) NULL,
  "authorization_code" character varying(60) NULL,
  "card_brand" character varying(30) NULL,
  "pix_txid" character varying(100) NULL,
  "first_due_date" date NULL,
  "notes" character varying(1000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_service_order_payment" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_service_order_payment_payment_method_id" FOREIGN KEY ("tenant_id", "payment_method_id") REFERENCES "payment_method" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_service_order_payment_service_order_id" FOREIGN KEY ("tenant_id", "service_order_id") REFERENCES "service_order" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_service_order_payment_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_service_order_payment_service_order_id" to table: "service_order_payment"
CREATE INDEX "ix_service_order_payment_service_order_id" ON "service_order_payment" ("tenant_id", "service_order_id");
-- Create index "ix_service_order_payment_tenant_id_payment_method_id" to table: "service_order_payment"
CREATE INDEX "ix_service_order_payment_tenant_id_payment_method_id" ON "service_order_payment" ("tenant_id", "payment_method_id");
