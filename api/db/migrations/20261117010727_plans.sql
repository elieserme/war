-- Create "plan" table
CREATE TABLE "plan" (
  "id" uuid NOT NULL,
  "code" character varying(50) NOT NULL,
  "name" character varying(100) NOT NULL,
  "description" character varying(500) NULL,
  "price" numeric(12,2) NOT NULL,
  "max_users" integer NULL,
  "max_stores" integer NULL,
  "active" boolean NOT NULL DEFAULT true,
  "public" boolean NOT NULL DEFAULT true,
  "is_default" boolean NOT NULL DEFAULT false,
  "sort_order" integer NOT NULL DEFAULT 0,
  "created_at" timestamptz NOT NULL,
  "updated_at" timestamptz NULL,
  CONSTRAINT "pk_plan" PRIMARY KEY ("id"),
  CONSTRAINT "ck_plan_default" CHECK ((NOT is_default) OR (active AND public)),
  CONSTRAINT "ck_plan_max_stores" CHECK ((max_stores IS NULL) OR (max_stores >= 1)),
  CONSTRAINT "ck_plan_max_users" CHECK ((max_users IS NULL) OR (max_users >= 1)),
  CONSTRAINT "ck_plan_price" CHECK (price >= (0)::numeric)
);
-- Create index "uq_plan_code" to table: "plan"
CREATE UNIQUE INDEX "uq_plan_code" ON "plan" ("code");
-- Create index "uq_plan_default" to table: "plan"
CREATE UNIQUE INDEX "uq_plan_default" ON "plan" ("is_default") WHERE is_default;
-- Create "subscription" table
CREATE TABLE "subscription" (
  "company_id" character varying(14) NOT NULL,
  "plan_id" uuid NOT NULL,
  "status" character varying(20) NOT NULL,
  "trial_ends_at" timestamptz NULL,
  "period_start" timestamptz NULL,
  "period_end" timestamptz NULL,
  "next_plan_id" uuid NULL,
  "last_paid_at" timestamptz NULL,
  "created_at" timestamptz NOT NULL,
  "updated_at" timestamptz NULL,
  CONSTRAINT "pk_subscription" PRIMARY KEY ("company_id"),
  CONSTRAINT "fk_subscription_company_id" FOREIGN KEY ("company_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_subscription_next_plan_id" FOREIGN KEY ("next_plan_id") REFERENCES "plan" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_subscription_plan_id" FOREIGN KEY ("plan_id") REFERENCES "plan" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_subscription_status" CHECK ((status)::text = ANY (ARRAY[('trialing'::character varying)::text, ('active'::character varying)::text, ('past_due'::character varying)::text, ('read_only'::character varying)::text, ('canceled'::character varying)::text]))
);
-- Create index "ix_subscription_plan_id" to table: "subscription"
CREATE INDEX "ix_subscription_plan_id" ON "subscription" ("plan_id");
-- Create index "ix_subscription_status" to table: "subscription"
CREATE INDEX "ix_subscription_status" ON "subscription" ("status");
-- The starting plans (prices and limits are edited in the admin); Essencial is the one of the signup
INSERT INTO "plan" ("id", "code", "name", "description", "price", "max_users", "max_stores", "is_default", "sort_order", "created_at") VALUES
  ('01a1f000-0000-7000-8000-000000000001', 'essencial', 'Essencial', 'Para começar: uma loja e poucos usuários', 79.90, 3, 1, true, 1, now()),
  ('01a1f000-0000-7000-8000-000000000002', 'profissional', 'Profissional', 'Para a loja que cresce, com filiais', 149.90, 10, 3, false, 2, now()),
  ('01a1f000-0000-7000-8000-000000000003', 'empresarial', 'Empresarial', 'Sem limite de usuários nem de lojas', 299.90, NULL, NULL, false, 3, now());
-- Every company of before the plans starts its trial now
INSERT INTO "subscription" ("company_id", "plan_id", "status", "trial_ends_at", "created_at")
SELECT "id", '01a1f000-0000-7000-8000-000000000001', 'trialing', now() + interval '14 days', now() FROM "company";
