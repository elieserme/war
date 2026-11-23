-- Create "platform_fiscal_settings" table
CREATE TABLE "platform_fiscal_settings" (
  "id" smallint NOT NULL DEFAULT 1,
  "cnpj" character varying(14) NULL,
  "legal_name" character varying(255) NULL,
  "trade_name" character varying(255) NULL,
  "municipal_registration" character varying(50) NULL,
  "tax_regime" character varying(30) NOT NULL DEFAULT 'simples_nacional',
  "email" character varying(255) NULL,
  "phone" character varying(30) NULL,
  "zip_code" character varying(8) NULL,
  "street" character varying(255) NULL,
  "number" character varying(255) NULL,
  "complement" character varying(255) NULL,
  "district" character varying(255) NULL,
  "city" character varying(255) NULL,
  "city_ibge_code" character varying(7) NULL,
  "state" character varying(2) NULL,
  "nfse_enabled" boolean NOT NULL DEFAULT false,
  "nfse_environment" character varying(20) NOT NULL DEFAULT 'homologacao',
  "nfse_provider" character varying(100) NULL,
  "nfse_city_environments" character varying(20)[] NOT NULL DEFAULT '{}',
  "nfse_city_credentials" character varying(30)[] NOT NULL DEFAULT '{}',
  "nfse_national_code" character varying(6) NULL,
  "nfse_municipal_code" character varying(20) NULL,
  "nfse_iss_rate" numeric(5,2) NULL,
  "nfse_special_regime" smallint NOT NULL DEFAULT 0,
  "nfse_description" character varying(500) NULL,
  "certificate_subject" character varying(500) NULL,
  "certificate_cnpj" character varying(14) NULL,
  "certificate_issuer" character varying(500) NULL,
  "certificate_serial" character varying(100) NULL,
  "certificate_thumbprint" character varying(100) NULL,
  "certificate_valid_from" timestamptz NULL,
  "certificate_valid_until" timestamptz NULL,
  "certificate_uploaded_at" timestamptz NULL,
  "certificate_uploaded_by" uuid NULL,
  "acbr_synced_at" timestamptz NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_platform_fiscal_settings" PRIMARY KEY ("id"),
  CONSTRAINT "ck_platform_fiscal_settings_nfse_environment" CHECK ((nfse_environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text])),
  CONSTRAINT "ck_platform_fiscal_settings_one" CHECK (id = 1),
  CONSTRAINT "ck_platform_fiscal_settings_tax_regime" CHECK ((tax_regime)::text = ANY (ARRAY[('mei'::character varying)::text, ('simples_nacional'::character varying)::text, ('simples_excesso'::character varying)::text, ('lucro_presumido'::character varying)::text, ('lucro_real'::character varying)::text]))
);
-- Create "platform_fiscal_document" table
CREATE TABLE "platform_fiscal_document" (
  "id" uuid NOT NULL,
  "company_id" character varying(14) NOT NULL,
  "invoice_id" uuid NOT NULL,
  "invoice_number" bigint NOT NULL,
  "kind" character varying(5) NOT NULL DEFAULT 'nfse',
  "environment" character varying(20) NOT NULL,
  "status" character varying(12) NOT NULL DEFAULT 'pending',
  "acbr_id" character varying(100) NULL,
  "series" character varying(5) NULL,
  "number" character varying(20) NULL,
  "access_key" character varying(60) NULL,
  "verification_code" character varying(60) NULL,
  "link_url" character varying(1000) NULL,
  "customer_name" character varying(300) NULL,
  "amount" numeric(15,2) NOT NULL,
  "request" jsonb NOT NULL,
  "messages" jsonb NOT NULL DEFAULT '[]',
  "issued_at" timestamptz NULL,
  "authorized_at" timestamptz NULL,
  "xml_path" character varying(255) NULL,
  "pdf_path" character varying(255) NULL,
  "cancel_reason" character varying(255) NULL,
  "cancel_requested_at" timestamptz NULL,
  "cancelled_at" timestamptz NULL,
  "next_check_at" timestamptz NULL,
  "created_at" timestamptz NOT NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_platform_fiscal_document" PRIMARY KEY ("id"),
  CONSTRAINT "fk_platform_fiscal_document_invoice_id" FOREIGN KEY ("invoice_id") REFERENCES "invoice" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_platform_fiscal_document_environment" CHECK ((environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text])),
  CONSTRAINT "ck_platform_fiscal_document_kind" CHECK ((kind)::text = 'nfse'::text),
  CONSTRAINT "ck_platform_fiscal_document_status" CHECK ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('authorized'::character varying)::text, ('rejected'::character varying)::text, ('error'::character varying)::text, ('cancelling'::character varying)::text, ('cancelled'::character varying)::text]))
);
-- Create index "ix_platform_fiscal_document_company_id" to table: "platform_fiscal_document"
CREATE INDEX "ix_platform_fiscal_document_company_id" ON "platform_fiscal_document" ("company_id", "created_at");
-- Create index "ix_platform_fiscal_document_created_at" to table: "platform_fiscal_document"
CREATE INDEX "ix_platform_fiscal_document_created_at" ON "platform_fiscal_document" ("created_at");
-- Create index "ix_platform_fiscal_document_invoice_id" to table: "platform_fiscal_document"
CREATE INDEX "ix_platform_fiscal_document_invoice_id" ON "platform_fiscal_document" ("invoice_id", "created_at");
-- Create index "ix_platform_fiscal_document_next_check_at" to table: "platform_fiscal_document"
CREATE INDEX "ix_platform_fiscal_document_next_check_at" ON "platform_fiscal_document" ("next_check_at") WHERE ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('cancelling'::character varying)::text]));
-- Create index "uq_platform_fiscal_document_invoice" to table: "platform_fiscal_document"
CREATE UNIQUE INDEX "uq_platform_fiscal_document_invoice" ON "platform_fiscal_document" ("invoice_id") WHERE ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('authorized'::character varying)::text, ('cancelling'::character varying)::text]));
