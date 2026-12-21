-- Create "fiscal_event" table
CREATE TABLE "fiscal_event" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "kind" character varying(15) NOT NULL,
  "environment" character varying(20) NOT NULL,
  "document_id" uuid NULL,
  "sequence" smallint NULL,
  "series" smallint NULL,
  "number_start" integer NULL,
  "number_end" integer NULL,
  "year" smallint NULL,
  "text" character varying(1000) NOT NULL,
  "status" character varying(12) NOT NULL DEFAULT 'pending',
  "acbr_id" character varying(100) NULL,
  "protocol" character varying(60) NULL,
  "messages" jsonb NOT NULL DEFAULT '[]',
  "xml_path" character varying(255) NULL,
  "pdf_path" character varying(255) NULL,
  "next_check_at" timestamptz NULL,
  "created_at" timestamptz NOT NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_fiscal_event" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_fiscal_event_document_id" FOREIGN KEY ("tenant_id", "document_id") REFERENCES "fiscal_document" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_fiscal_event_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_fiscal_event_correction" CHECK (((kind)::text <> 'correction'::text) OR ((document_id IS NOT NULL) AND (sequence >= 1) AND (sequence <= 20))),
  CONSTRAINT "ck_fiscal_event_environment" CHECK ((environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text])),
  CONSTRAINT "ck_fiscal_event_inutilization" CHECK (((kind)::text <> 'inutilization'::text) OR ((series IS NOT NULL) AND (year IS NOT NULL) AND (number_start >= 1) AND (number_end >= number_start))),
  CONSTRAINT "ck_fiscal_event_kind" CHECK ((kind)::text = ANY (ARRAY[('correction'::character varying)::text, ('inutilization'::character varying)::text])),
  CONSTRAINT "ck_fiscal_event_status" CHECK ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('registered'::character varying)::text, ('rejected'::character varying)::text, ('error'::character varying)::text]))
);
-- Create index "ix_fiscal_event_document_id" to table: "fiscal_event"
CREATE INDEX "ix_fiscal_event_document_id" ON "fiscal_event" ("tenant_id", "document_id", "created_at");
-- Create index "ix_fiscal_event_kind" to table: "fiscal_event"
CREATE INDEX "ix_fiscal_event_kind" ON "fiscal_event" ("tenant_id", "kind", "created_at");
-- Create index "ix_fiscal_event_next_check_at" to table: "fiscal_event"
CREATE INDEX "ix_fiscal_event_next_check_at" ON "fiscal_event" ("next_check_at") WHERE ((status)::text = 'pending'::text);
