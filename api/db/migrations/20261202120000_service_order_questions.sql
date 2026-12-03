-- Create "service_order_question" table
CREATE TABLE "service_order_question" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "question" character varying(500) NOT NULL,
  "answer_type" character varying(10) NOT NULL DEFAULT 'text',
  "options" text[] NOT NULL DEFAULT '{}',
  "required" boolean NOT NULL DEFAULT false,
  "position" smallint NOT NULL DEFAULT 0,
  "active" boolean NOT NULL DEFAULT true,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_service_order_question" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_service_order_question_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_service_order_question_answer_type" CHECK ((answer_type)::text = ANY (ARRAY[('text'::character varying)::text, ('yes_no'::character varying)::text, ('choice'::character varying)::text]))
);
-- Create index "ix_service_order_question_position" to table: "service_order_question"
CREATE INDEX "ix_service_order_question_position" ON "service_order_question" ("tenant_id", "position");
-- Create "service_order_answer" table
CREATE TABLE "service_order_answer" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "service_order_id" uuid NOT NULL,
  "line" smallint NOT NULL,
  "question_id" uuid NOT NULL,
  "question" character varying(500) NOT NULL,
  "answer_type" character varying(10) NOT NULL,
  "answer" character varying(2000) NOT NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_service_order_answer" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_service_order_answer_question_id" FOREIGN KEY ("tenant_id", "question_id") REFERENCES "service_order_question" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_service_order_answer_service_order_id" FOREIGN KEY ("tenant_id", "service_order_id") REFERENCES "service_order" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_service_order_answer_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_service_order_answer_answer_type" CHECK ((answer_type)::text = ANY (ARRAY[('text'::character varying)::text, ('yes_no'::character varying)::text, ('choice'::character varying)::text]))
);
-- Create index "ix_service_order_answer_question_id" to table: "service_order_answer"
CREATE INDEX "ix_service_order_answer_question_id" ON "service_order_answer" ("tenant_id", "question_id");
-- Create index "ix_service_order_answer_service_order_id" to table: "service_order_answer"
CREATE INDEX "ix_service_order_answer_service_order_id" ON "service_order_answer" ("tenant_id", "service_order_id");
-- The questionnaire of the opening (04 §11.4): who opens or works on orders reads the
-- questions; the admin and the manager register them (the owner passes every check)
UPDATE "role" SET "permission_codes" = array_append("permission_codes", 'service_order_questions.read')
WHERE ('service_orders.create' = ANY ("permission_codes") OR 'service_orders.update' = ANY ("permission_codes"))
  AND NOT 'service_order_questions.read' = ANY ("permission_codes");
UPDATE "role" SET "permission_codes" = "permission_codes" || ARRAY['service_order_questions.create', 'service_order_questions.update',
  'service_order_questions.delete', 'service_order_questions.trash', 'service_order_questions.audit']
WHERE "tenant_id" IS NOT NULL AND "is_system" AND "code" IN ('admin', 'manager')
  AND NOT 'service_order_questions.create' = ANY ("permission_codes");
