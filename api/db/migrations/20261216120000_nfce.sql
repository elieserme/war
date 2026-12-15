-- Modify "fiscal_document" table
ALTER TABLE "fiscal_document" DROP CONSTRAINT "ck_fiscal_document_kind", ADD CONSTRAINT "ck_fiscal_document_kind" CHECK ((kind)::text = ANY (ARRAY[('nfe'::character varying)::text, ('nfce'::character varying)::text, ('nfse'::character varying)::text])), ADD COLUMN "qr_code" character varying(1000) NULL, ADD COLUMN "consult_url" character varying(255) NULL;
-- Drop index "uq_fiscal_document_number" from table: "fiscal_document"
DROP INDEX "uq_fiscal_document_number";
-- Create index "uq_fiscal_document_number" to table: "fiscal_document"
CREATE UNIQUE INDEX "uq_fiscal_document_number" ON "fiscal_document" ("tenant_id", "kind", "environment", "series", "number") WHERE (((kind)::text = ANY (ARRAY[('nfe'::character varying)::text, ('nfce'::character varying)::text])) AND ((status)::text <> ALL (ARRAY[('rejected'::character varying)::text, ('error'::character varying)::text])));
-- Modify "fiscal_event" table
ALTER TABLE "fiscal_event" ADD CONSTRAINT "ck_fiscal_event_model" CHECK (model = ANY (ARRAY[55, 65])), ADD COLUMN "model" smallint NOT NULL DEFAULT 55;
-- Modify "fiscal_settings" table
ALTER TABLE "fiscal_settings" ADD CONSTRAINT "ck_fiscal_settings_nfce_environment" CHECK ((nfce_environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text])), ADD COLUMN "nfce_enabled" boolean NOT NULL DEFAULT false, ADD COLUMN "nfce_environment" character varying(20) NOT NULL DEFAULT 'homologacao', ADD COLUMN "nfce_series" smallint NOT NULL DEFAULT 1, ADD COLUMN "nfce_next_number_homologacao" integer NOT NULL DEFAULT 1, ADD COLUMN "nfce_next_number_producao" integer NOT NULL DEFAULT 1, ADD COLUMN "nfce_csc_id" integer NULL, ADD COLUMN "nfce_csc_sealed" text NULL;
