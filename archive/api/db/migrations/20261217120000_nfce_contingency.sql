-- Modify "fiscal_document" table
ALTER TABLE "fiscal_document" ADD COLUMN "contingency" jsonb NULL;
-- Create "nfce_station" table
CREATE TABLE "nfce_station" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "name" character varying(100) NOT NULL,
  "series" smallint NOT NULL,
  "seen_at" timestamptz NOT NULL,
  "created_at" timestamptz NOT NULL,
  "created_by" uuid NULL,
  CONSTRAINT "pk_nfce_station" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_nfce_station_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_nfce_station_series" CHECK ((series >= 1) AND (series <= 889))
);
-- Create index "uq_nfce_station_series" to table: "nfce_station"
CREATE UNIQUE INDEX "uq_nfce_station_series" ON "nfce_station" ("tenant_id", "series");
