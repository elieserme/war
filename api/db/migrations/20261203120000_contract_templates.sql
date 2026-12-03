-- Create "contract_template" table
CREATE TABLE "contract_template" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "kind" character varying(20) NOT NULL,
  "name" character varying(255) NOT NULL,
  "body" character varying(50000) NOT NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_contract_template" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_contract_template_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_contract_template_kind" CHECK ((kind)::text = ANY (ARRAY[('sale'::character varying)::text, ('service_order'::character varying)::text]))
);
-- Create index "uq_contract_template_kind" to table: "contract_template"
CREATE UNIQUE INDEX "uq_contract_template_kind" ON "contract_template" ("tenant_id", "kind");
-- The contracts of the sale and of the service order (04 §8.1): the admin and the manager
-- personalize them (the owner passes every check)
UPDATE "role" SET "permission_codes" = "permission_codes" || ARRAY['contract_templates.read', 'contract_templates.create',
  'contract_templates.update', 'contract_templates.delete', 'contract_templates.trash', 'contract_templates.audit']
WHERE "tenant_id" IS NOT NULL AND "is_system" AND "code" IN ('admin', 'manager')
  AND NOT 'contract_templates.read' = ANY ("permission_codes");
