-- Create "platform_partner" table
CREATE TABLE "platform_partner" (
  "id" uuid NOT NULL,
  "kind" character varying(20) NOT NULL DEFAULT 'other',
  "name" character varying(255) NOT NULL,
  "document" character varying(14) NULL,
  "email" character varying(255) NULL,
  "phone" character varying(20) NULL,
  "referral_code" character varying(30) NOT NULL,
  "commission_percent" numeric(5,2) NOT NULL DEFAULT 0,
  "commission_months" integer NULL,
  "pix_key" character varying(255) NULL,
  "status" character varying(20) NOT NULL DEFAULT 'active',
  "notes" character varying(2000) NULL,
  "created_at" timestamptz NOT NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  CONSTRAINT "pk_platform_partner" PRIMARY KEY ("id"),
  CONSTRAINT "ck_platform_partner_kind" CHECK ((kind)::text = ANY ((ARRAY['consultant'::character varying, 'accountant'::character varying, 'other'::character varying])::text[])),
  CONSTRAINT "ck_platform_partner_status" CHECK ((status)::text = ANY ((ARRAY['active'::character varying, 'inactive'::character varying])::text[])),
  CONSTRAINT "ck_platform_partner_commission_percent" CHECK ((commission_percent >= (0)::numeric) AND (commission_percent <= (100)::numeric)),
  CONSTRAINT "ck_platform_partner_commission_months" CHECK ((commission_months IS NULL) OR (commission_months > 0))
);
-- Create index "uq_platform_partner_referral_code" to table: "platform_partner"
CREATE UNIQUE INDEX "uq_platform_partner_referral_code" ON "platform_partner" ("referral_code");
-- Create "partner_payout" table
CREATE TABLE "partner_payout" (
  "id" uuid NOT NULL,
  "partner_id" uuid NOT NULL,
  "amount" numeric(12,2) NOT NULL,
  "paid_at" date NOT NULL,
  "method" character varying(30) NOT NULL,
  "reference" character varying(255) NULL,
  "account_id" uuid NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_partner_payout" PRIMARY KEY ("id"),
  CONSTRAINT "fk_partner_payout_partner_id" FOREIGN KEY ("partner_id") REFERENCES "platform_partner" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_partner_payout_account_id" FOREIGN KEY ("account_id") REFERENCES "platform_account" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_partner_payout_amount" CHECK (amount > (0)::numeric)
);
-- Create index "ix_partner_payout_partner_id" to table: "partner_payout"
CREATE INDEX "ix_partner_payout_partner_id" ON "partner_payout" ("partner_id");
-- Create "partner_commission" table
CREATE TABLE "partner_commission" (
  "id" uuid NOT NULL,
  "partner_id" uuid NOT NULL,
  "company_id" character varying(14) NOT NULL,
  "company_name" character varying(255) NOT NULL,
  "invoice_id" uuid NOT NULL,
  "base" numeric(12,2) NOT NULL,
  "percent" numeric(5,2) NOT NULL,
  "amount" numeric(12,2) NOT NULL,
  "payout_id" uuid NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_partner_commission" PRIMARY KEY ("id"),
  CONSTRAINT "fk_partner_commission_partner_id" FOREIGN KEY ("partner_id") REFERENCES "platform_partner" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_partner_commission_invoice_id" FOREIGN KEY ("invoice_id") REFERENCES "invoice" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_partner_commission_payout_id" FOREIGN KEY ("payout_id") REFERENCES "partner_payout" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_partner_commission_amount" CHECK (amount <> (0)::numeric)
);
-- Create index "ix_partner_commission_partner_id" to table: "partner_commission"
CREATE INDEX "ix_partner_commission_partner_id" ON "partner_commission" ("partner_id", "payout_id");
-- Create index "ix_partner_commission_invoice_id" to table: "partner_commission"
CREATE INDEX "ix_partner_commission_invoice_id" ON "partner_commission" ("invoice_id");
-- Create index "uq_partner_commission_invoice" to table: "partner_commission": one commission per paid invoice
CREATE UNIQUE INDEX "uq_partner_commission_invoice" ON "partner_commission" ("invoice_id") WHERE (amount > (0)::numeric);
-- Create index "ix_partner_commission_payout_id" to table: "partner_commission"
CREATE INDEX "ix_partner_commission_payout_id" ON "partner_commission" ("payout_id");
-- Modify "subscription" table
ALTER TABLE "subscription" ADD COLUMN "partner_id" uuid NULL, ADD COLUMN "partner_since" timestamptz NULL, ADD CONSTRAINT "fk_subscription_partner_id" FOREIGN KEY ("partner_id") REFERENCES "platform_partner" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION;
-- Create index "ix_subscription_partner_id" to table: "subscription"
CREATE INDEX "ix_subscription_partner_id" ON "subscription" ("partner_id");
-- Modify "platform_account" table
ALTER TABLE "platform_account" ADD CONSTRAINT "fk_platform_account_partner_id" FOREIGN KEY ("partner_id") REFERENCES "platform_partner" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION, ADD CONSTRAINT "ck_platform_account_partner" CHECK (((role)::text = 'partner'::text) = (partner_id IS NOT NULL));
-- Create index "ix_platform_account_partner_id" to table: "platform_account"
CREATE INDEX "ix_platform_account_partner_id" ON "platform_account" ("partner_id");
