-- Create "fiscal_document" table
CREATE TABLE "fiscal_document" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "kind" character varying(5) NOT NULL,
  "environment" character varying(20) NOT NULL,
  "source_type" character varying(20) NOT NULL,
  "source_id" uuid NOT NULL,
  "source_code" character varying(30) NOT NULL,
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
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_fiscal_document" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_fiscal_document_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_fiscal_document_environment" CHECK ((environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text])),
  CONSTRAINT "ck_fiscal_document_kind" CHECK ((kind)::text = ANY (ARRAY[('nfe'::character varying)::text, ('nfse'::character varying)::text])),
  CONSTRAINT "ck_fiscal_document_source_type" CHECK ((source_type)::text = ANY (ARRAY[('service_order'::character varying)::text, ('sales_order'::character varying)::text])),
  CONSTRAINT "ck_fiscal_document_status" CHECK ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('authorized'::character varying)::text, ('rejected'::character varying)::text, ('error'::character varying)::text, ('cancelling'::character varying)::text, ('cancelled'::character varying)::text]))
);
-- Create index "ix_fiscal_document_created_at" to table: "fiscal_document"
CREATE INDEX "ix_fiscal_document_created_at" ON "fiscal_document" ("tenant_id", "created_at");
-- Create index "ix_fiscal_document_next_check_at" to table: "fiscal_document"
CREATE INDEX "ix_fiscal_document_next_check_at" ON "fiscal_document" ("next_check_at") WHERE ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('cancelling'::character varying)::text]));
-- Create index "uq_fiscal_document_source" to table: "fiscal_document"
CREATE UNIQUE INDEX "uq_fiscal_document_source" ON "fiscal_document" ("tenant_id", "source_type", "source_id", "kind") WHERE ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('authorized'::character varying)::text, ('cancelling'::character varying)::text]));
-- fiscal.issue (auth/catalog) for the admin and the manager of the companies that exist
UPDATE public.role SET permission_codes = array_append(permission_codes, 'fiscal.issue')
WHERE tenant_id IS NOT NULL AND is_system AND code IN ('admin', 'manager') AND NOT ('fiscal.issue' = ANY (permission_codes));
