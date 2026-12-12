-- Modify "store" table
ALTER TABLE "store" ADD COLUMN "state_registration" character varying(30) NULL, ADD COLUMN "email" character varying(255) NULL, ADD COLUMN "phone" character varying(20) NULL, ADD COLUMN "zip_code" character varying(8) NULL, ADD COLUMN "street" character varying(255) NULL, ADD COLUMN "number" character varying(20) NULL, ADD COLUMN "complement" character varying(255) NULL, ADD COLUMN "district" character varying(255) NULL, ADD COLUMN "city" character varying(255) NULL, ADD COLUMN "city_ibge_code" character varying(7) NULL, ADD COLUMN "state" character varying(2) NULL, ADD COLUMN "image_path" character varying(500) NULL, ADD COLUMN "is_headquarters" boolean NOT NULL DEFAULT false;
-- The first store of each company is its headquarters
UPDATE "store" SET "is_headquarters" = true WHERE "id" IN (SELECT DISTINCT ON ("tenant_id") "id" FROM "store" ORDER BY "tenant_id", "created_at" NULLS FIRST, "id");
-- Create index "uq_store_headquarters" to table: "store"
CREATE UNIQUE INDEX "uq_store_headquarters" ON "store" ("tenant_id") WHERE "is_headquarters";
