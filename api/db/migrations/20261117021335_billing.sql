-- Modify "subscription" table
ALTER TABLE "subscription" ADD CONSTRAINT "ck_subscription_discount" CHECK ((discount_percent IS NULL) OR ((discount_percent > (0)::numeric) AND (discount_percent <= (100)::numeric))), ADD COLUMN "discount_percent" numeric(5,2) NULL, ADD COLUMN "discount_until" timestamptz NULL;
-- Create "payment_event" table
CREATE TABLE "payment_event" (
  "id" uuid NOT NULL,
  "provider" character varying(30) NOT NULL,
  "external_id" character varying(100) NOT NULL,
  "topic" character varying(50) NOT NULL,
  "resource_id" character varying(100) NULL,
  "payload" jsonb NOT NULL,
  "received_at" timestamptz NOT NULL,
  "processed_at" timestamptz NULL,
  "error" text NULL,
  CONSTRAINT "pk_payment_event" PRIMARY KEY ("id")
);
-- Create index "uq_payment_event_external_id" to table: "payment_event"
CREATE UNIQUE INDEX "uq_payment_event_external_id" ON "payment_event" ("provider", "external_id");
-- Create "invoice" table
CREATE TABLE "invoice" (
  "id" uuid NOT NULL,
  "number" bigint NOT NULL GENERATED ALWAYS AS IDENTITY,
  "company_id" character varying(14) NOT NULL,
  "company_name" character varying(255) NOT NULL,
  "plan_id" uuid NOT NULL,
  "period_start" timestamptz NOT NULL,
  "period_end" timestamptz NOT NULL,
  "amount" numeric(12,2) NOT NULL,
  "discount" numeric(12,2) NOT NULL DEFAULT 0,
  "credit_applied" numeric(12,2) NOT NULL DEFAULT 0,
  "total" numeric(12,2) NOT NULL,
  "refunded" numeric(12,2) NOT NULL DEFAULT 0,
  "paid_amount" numeric(12,2) NULL,
  "status" character varying(20) NOT NULL,
  "due_at" timestamptz NOT NULL,
  "paid_at" timestamptz NULL,
  "payment_method" character varying(30) NULL,
  "mp_payment_id" character varying(50) NULL,
  "pending_payment_id" character varying(30) NULL,
  "note" character varying(500) NULL,
  "due_soon_sent_at" timestamptz NULL,
  "overdue_sent_at" timestamptz NULL,
  "read_only_sent_at" timestamptz NULL,
  "created_at" timestamptz NOT NULL,
  "updated_at" timestamptz NULL,
  CONSTRAINT "pk_invoice" PRIMARY KEY ("id"),
  CONSTRAINT "fk_invoice_plan_id" FOREIGN KEY ("plan_id") REFERENCES "plan" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_invoice_amounts" CHECK ((amount >= (0)::numeric) AND (discount >= (0)::numeric) AND (credit_applied >= (0)::numeric) AND (total >= (0)::numeric) AND (refunded >= (0)::numeric)),
  CONSTRAINT "ck_invoice_status" CHECK ((status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text, ('void'::character varying)::text, ('refunded'::character varying)::text]))
);
-- Create index "ix_invoice_company_id" to table: "invoice"
CREATE INDEX "ix_invoice_company_id" ON "invoice" ("company_id", "period_start");
-- Create index "ix_invoice_mp_payment_id" to table: "invoice"
CREATE INDEX "ix_invoice_mp_payment_id" ON "invoice" ("mp_payment_id");
-- Create index "ix_invoice_plan_id" to table: "invoice"
CREATE INDEX "ix_invoice_plan_id" ON "invoice" ("plan_id");
-- Create index "ix_invoice_status" to table: "invoice"
CREATE INDEX "ix_invoice_status" ON "invoice" ("status", "due_at");
-- Create index "uq_invoice_number" to table: "invoice"
CREATE UNIQUE INDEX "uq_invoice_number" ON "invoice" ("number");
-- Create index "uq_invoice_period" to table: "invoice"
CREATE UNIQUE INDEX "uq_invoice_period" ON "invoice" ("company_id", "period_start") WHERE ((status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text]));
-- Create "company_credit" table
CREATE TABLE "company_credit" (
  "id" uuid NOT NULL,
  "company_id" character varying(14) NOT NULL,
  "amount" numeric(12,2) NOT NULL,
  "invoice_id" uuid NULL,
  "reason" character varying(500) NULL,
  "account_id" uuid NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_company_credit" PRIMARY KEY ("id"),
  CONSTRAINT "fk_company_credit_account_id" FOREIGN KEY ("account_id") REFERENCES "platform_account" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_company_credit_company_id" FOREIGN KEY ("company_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_company_credit_invoice_id" FOREIGN KEY ("invoice_id") REFERENCES "invoice" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_company_credit_amount" CHECK (amount <> (0)::numeric)
);
-- Create index "ix_company_credit_account_id" to table: "company_credit"
CREATE INDEX "ix_company_credit_account_id" ON "company_credit" ("account_id");
-- Create index "ix_company_credit_company_id" to table: "company_credit"
CREATE INDEX "ix_company_credit_company_id" ON "company_credit" ("company_id");
-- Create index "ix_company_credit_invoice_id" to table: "company_credit"
CREATE INDEX "ix_company_credit_invoice_id" ON "company_credit" ("invoice_id");
-- Create "invoice_refund" table
CREATE TABLE "invoice_refund" (
  "id" uuid NOT NULL,
  "invoice_id" uuid NOT NULL,
  "amount" numeric(12,2) NOT NULL,
  "reason" character varying(500) NOT NULL,
  "mp_refund_id" character varying(50) NULL,
  "account_id" uuid NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_invoice_refund" PRIMARY KEY ("id"),
  CONSTRAINT "fk_invoice_refund_account_id" FOREIGN KEY ("account_id") REFERENCES "platform_account" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_invoice_refund_invoice_id" FOREIGN KEY ("invoice_id") REFERENCES "invoice" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_invoice_refund_amount" CHECK (amount > (0)::numeric)
);
-- Create index "ix_invoice_refund_account_id" to table: "invoice_refund"
CREATE INDEX "ix_invoice_refund_account_id" ON "invoice_refund" ("account_id");
-- Create index "ix_invoice_refund_invoice_id" to table: "invoice_refund"
CREATE INDEX "ix_invoice_refund_invoice_id" ON "invoice_refund" ("invoice_id");
