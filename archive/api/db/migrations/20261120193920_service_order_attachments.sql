-- Create "attachment" table
CREATE TABLE "attachment" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "entity_type" character varying(40) NOT NULL,
  "entity_id" uuid NOT NULL,
  "kind" character varying(20) NOT NULL DEFAULT 'document',
  "path" character varying(500) NOT NULL,
  "thumb_path" character varying(500) NULL,
  "file_name" character varying(255) NOT NULL,
  "mime_type" character varying(100) NOT NULL,
  "size_bytes" integer NOT NULL,
  "checksum_sha256" character varying(64) NOT NULL,
  "description" character varying(255) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_attachment" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_attachment_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_attachment_kind" CHECK ((kind)::text = ANY (ARRAY[('document'::character varying)::text, ('photo'::character varying)::text, ('other'::character varying)::text]))
);
-- Create index "ix_attachment_entity" to table: "attachment"
CREATE INDEX "ix_attachment_entity" ON "attachment" ("tenant_id", "entity_type", "entity_id");
