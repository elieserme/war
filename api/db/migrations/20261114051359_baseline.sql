-- Create extension "unaccent"
CREATE EXTENSION "unaccent" WITH SCHEMA "public" VERSION "1.1";
-- Create extension "pg_trgm"
CREATE EXTENSION "pg_trgm" WITH SCHEMA "public" VERSION "1.6";
-- Create "company" table
CREATE TABLE "public"."company" (
  "id" character varying(14) NOT NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  "legal_name" character varying(255) NOT NULL,
  "trade_name" character varying(255) NOT NULL,
  "tax_regime" character varying(30) NOT NULL DEFAULT 'simples_nacional',
  "state_registration" character varying(255) NULL,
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
  "status" character varying(20) NOT NULL DEFAULT 'active',
  "terms_version" character varying(20) NULL,
  "logo_path" character varying(500) NULL,
  "last_access_at" timestamptz NULL,
  "inactivity_warnings" smallint NOT NULL DEFAULT 0,
  "inactivity_warned_at" timestamptz NULL,
  CONSTRAINT "pk_company" PRIMARY KEY ("id"),
  CONSTRAINT "ck_company_status" CHECK ((status)::text = ANY (ARRAY[('active'::character varying)::text, ('suspended'::character varying)::text, ('cancelled'::character varying)::text])),
  CONSTRAINT "ck_company_tax_regime" CHECK ((tax_regime)::text = ANY (ARRAY[('mei'::character varying)::text, ('simples_nacional'::character varying)::text, ('simples_excesso'::character varying)::text, ('lucro_presumido'::character varying)::text, ('lucro_real'::character varying)::text]))
);
-- Create index "ix_company_last_access_at" to table: "company"
CREATE INDEX "ix_company_last_access_at" ON "public"."company" ("last_access_at");
-- Create "company_deletion" table
CREATE TABLE "public"."company_deletion" (
  "company_id" character varying(14) NOT NULL,
  "deleted_at" timestamptz NOT NULL,
  "trade_name" character varying(255) NOT NULL,
  "last_access_at" timestamptz NULL,
  "users_left" integer NOT NULL,
  "files_deleted" integer NOT NULL,
  CONSTRAINT "pk_company_deletion" PRIMARY KEY ("company_id", "deleted_at")
);
-- Create "email_outbox" table
CREATE TABLE "public"."email_outbox" (
  "id" uuid NOT NULL,
  "company_id" character varying(14) NULL,
  "to_email" character varying(255) NOT NULL,
  "template" character varying(50) NOT NULL,
  "payload" jsonb NOT NULL DEFAULT '{}',
  "status" character varying(20) NOT NULL DEFAULT 'pending',
  "attempts" smallint NOT NULL DEFAULT 0,
  "last_error" text NULL,
  "send_after" timestamptz NOT NULL,
  "sent_at" timestamptz NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_email_outbox" PRIMARY KEY ("id"),
  CONSTRAINT "ck_email_outbox_status" CHECK ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('sent'::character varying)::text, ('failed'::character varying)::text]))
);
-- Create index "ix_email_outbox_send_after" to table: "email_outbox"
CREATE INDEX "ix_email_outbox_send_after" ON "public"."email_outbox" ("send_after") WHERE ((status)::text = 'pending'::text);
-- Create "permission" table
CREATE TABLE "public"."permission" (
  "code" character varying(100) NOT NULL,
  "module" character varying(50) NOT NULL,
  "description" character varying(255) NOT NULL,
  CONSTRAINT "pk_permission" PRIMARY KEY ("code")
);
-- Create "search_text" function
CREATE FUNCTION "public"."search_text" ("value" text) RETURNS text LANGUAGE sql STRICT IMMUTABLE PARALLEL SAFE AS $$ select lower(public.unaccent('public.unaccent'::regdictionary, value)) $$;
-- Create "audit_revision" table
CREATE TABLE "public"."audit_revision" (
  "tenant_id" character varying(14) NOT NULL,
  "id" bigint NOT NULL GENERATED ALWAYS AS IDENTITY,
  "timestamp" bigint NOT NULL,
  "user_id" uuid NULL,
  CONSTRAINT "pk_audit_revision" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_audit_revision_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_audit_revision_user_id" to table: "audit_revision"
CREATE INDEX "ix_audit_revision_user_id" ON "public"."audit_revision" ("tenant_id", "user_id");
-- Create "audit_record" table
CREATE TABLE "public"."audit_record" (
  "tenant_id" character varying(14) NOT NULL,
  "revision_id" bigint NOT NULL,
  "entity_type" character varying(100) NOT NULL,
  "entity_id" uuid NOT NULL,
  "rev_type" smallint NOT NULL,
  "data" jsonb NOT NULL,
  CONSTRAINT "pk_audit_record" PRIMARY KEY ("tenant_id", "revision_id", "entity_type", "entity_id"),
  CONSTRAINT "fk_audit_record_revision_id" FOREIGN KEY ("tenant_id", "revision_id") REFERENCES "public"."audit_revision" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_audit_record_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_audit_record_rev_type" CHECK (rev_type = ANY (ARRAY[0, 1, 2]))
);
-- Create index "ix_audit_record_entity" to table: "audit_record"
CREATE INDEX "ix_audit_record_entity" ON "public"."audit_record" ("tenant_id", "entity_type", "entity_id", "revision_id");
-- Create index "ix_audit_record_rev_type" to table: "audit_record"
CREATE INDEX "ix_audit_record_rev_type" ON "public"."audit_record" ("tenant_id", "entity_type", "rev_type");
-- Create "brand" table
CREATE TABLE "public"."brand" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "name" character varying(255) NOT NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_brand" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_brand_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "uq_brand_name" to table: "brand"
CREATE UNIQUE INDEX "uq_brand_name" ON "public"."brand" ("tenant_id", "name");
-- Create "brand_model" table
CREATE TABLE "public"."brand_model" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "brand_id" uuid NOT NULL,
  "name" character varying(255) NOT NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_brand_model" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_brand_model_brand_id" FOREIGN KEY ("tenant_id", "brand_id") REFERENCES "public"."brand" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_brand_model_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_brand_model_brand_id" to table: "brand_model"
CREATE INDEX "ix_brand_model_brand_id" ON "public"."brand_model" ("tenant_id", "brand_id");
-- Create index "uq_brand_model_name_brand_id" to table: "brand_model"
CREATE UNIQUE INDEX "uq_brand_model_name_brand_id" ON "public"."brand_model" ("tenant_id", "name", "brand_id");
-- Create "store" table
CREATE TABLE "public"."store" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "name" character varying(255) NOT NULL,
  "cnpj" character varying(14) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_store" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_store_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "uq_store_name" to table: "store"
CREATE UNIQUE INDEX "uq_store_name" ON "public"."store" ("tenant_id", "name");
-- Create "financial_account" table
CREATE TABLE "public"."financial_account" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "name" character varying(255) NOT NULL,
  "kind" character varying(30) NOT NULL,
  "store_id" uuid NULL,
  "bank_code" character varying(3) NULL,
  "bank_name" character varying(255) NULL,
  "agency" character varying(20) NULL,
  "account_number" character varying(30) NULL,
  "pix_key" character varying(255) NULL,
  "opening_balance" numeric(15,2) NOT NULL DEFAULT 0,
  "opening_date" date NOT NULL,
  "current_balance" numeric(15,2) NOT NULL DEFAULT 0,
  "color" character varying(7) NULL,
  "active" boolean NOT NULL DEFAULT true,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_financial_account" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_financial_account_store_id" FOREIGN KEY ("tenant_id", "store_id") REFERENCES "public"."store" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_account_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_financial_account_kind" CHECK ((kind)::text = ANY (ARRAY[('cash'::character varying)::text, ('checking'::character varying)::text, ('savings'::character varying)::text, ('digital_wallet'::character varying)::text, ('card_receivables'::character varying)::text, ('investment'::character varying)::text]))
);
-- Create index "ix_financial_account_tenant_id_store_id" to table: "financial_account"
CREATE INDEX "ix_financial_account_tenant_id_store_id" ON "public"."financial_account" ("tenant_id", "store_id");
-- Create "cash_session" table
CREATE TABLE "public"."cash_session" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "store_id" uuid NOT NULL,
  "financial_account_id" uuid NOT NULL,
  "operator_id" uuid NOT NULL,
  "status" character varying(10) NOT NULL DEFAULT 'open',
  "opened_at" timestamptz NOT NULL,
  "opening_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "closed_at" timestamptz NULL,
  "closing_amount_declared" numeric(15,2) NULL,
  "closing_amount_expected" numeric(15,2) NULL,
  "difference" numeric(15,2) NULL,
  "closing_summary" jsonb NULL,
  "notes" character varying(5000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_cash_session" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_cash_session_financial_account_id" FOREIGN KEY ("tenant_id", "financial_account_id") REFERENCES "public"."financial_account" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_cash_session_store_id" FOREIGN KEY ("tenant_id", "store_id") REFERENCES "public"."store" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_cash_session_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_cash_session_status" CHECK ((status)::text = ANY (ARRAY[('open'::character varying)::text, ('closed'::character varying)::text]))
);
-- Create index "ix_cash_session_operator_id_status" to table: "cash_session"
CREATE INDEX "ix_cash_session_operator_id_status" ON "public"."cash_session" ("tenant_id", "operator_id", "status");
-- Create index "ix_cash_session_tenant_id_financial_account_id" to table: "cash_session"
CREATE INDEX "ix_cash_session_tenant_id_financial_account_id" ON "public"."cash_session" ("tenant_id", "financial_account_id");
-- Create index "ix_cash_session_tenant_id_store_id" to table: "cash_session"
CREATE INDEX "ix_cash_session_tenant_id_store_id" ON "public"."cash_session" ("tenant_id", "store_id");
-- Create index "uq_cash_session_open" to table: "cash_session"
CREATE UNIQUE INDEX "uq_cash_session_open" ON "public"."cash_session" ("tenant_id", "operator_id", "store_id") WHERE ((status)::text = 'open'::text);
-- Create "color" table
CREATE TABLE "public"."color" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "name" character varying(255) NOT NULL,
  "rgb" character varying(9) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_color" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_color_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "uq_color_name" to table: "color"
CREATE UNIQUE INDEX "uq_color_name" ON "public"."color" ("tenant_id", "name");
-- Create "cost_center" table
CREATE TABLE "public"."cost_center" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "code" character varying(50) NULL,
  "name" character varying(255) NOT NULL,
  "active" boolean NOT NULL DEFAULT true,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_cost_center" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_cost_center_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create "custom_user" table
CREATE TABLE "public"."custom_user" (
  "id" uuid NOT NULL,
  "name" character varying(255) NOT NULL,
  "email" character varying(255) NOT NULL,
  "password_hash" character varying(255) NOT NULL,
  "phone" character varying(30) NULL,
  "locale" character varying(10) NOT NULL DEFAULT 'pt-BR',
  "terms_accepted_at" timestamptz NULL,
  "password_changed_at" timestamptz NULL,
  "avatar_path" character varying(500) NULL,
  "last_login_at" timestamptz NULL,
  "last_tenant_id" character varying(14) NULL,
  "failed_login_count" integer NOT NULL DEFAULT 0,
  "locked_until" timestamptz NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_custom_user" PRIMARY KEY ("id"),
  CONSTRAINT "fk_custom_user_last_tenant_id" FOREIGN KEY ("last_tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE SET NULL
);
-- Create index "ix_custom_user_last_tenant_id" to table: "custom_user"
CREATE INDEX "ix_custom_user_last_tenant_id" ON "public"."custom_user" ("last_tenant_id");
-- Create index "uq_custom_user_email" to table: "custom_user"
CREATE UNIQUE INDEX "uq_custom_user_email" ON "public"."custom_user" ("email");
-- Create "document_sequence" table
CREATE TABLE "public"."document_sequence" (
  "tenant_id" character varying(14) NOT NULL,
  "key" character varying(50) NOT NULL,
  "prefix" character varying(10) NOT NULL,
  "padding" smallint NOT NULL,
  "next_value" bigint NOT NULL,
  CONSTRAINT "pk_document_sequence" PRIMARY KEY ("tenant_id", "key"),
  CONSTRAINT "fk_document_sequence_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create "financial_category" table
CREATE TABLE "public"."financial_category" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "parent_id" uuid NULL,
  "code" character varying(50) NULL,
  "name" character varying(255) NOT NULL,
  "kind" character varying(20) NOT NULL,
  "dre_group" character varying(30) NULL,
  "is_system" boolean NOT NULL DEFAULT false,
  "active" boolean NOT NULL DEFAULT true,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_financial_category" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_financial_category_parent_id" FOREIGN KEY ("tenant_id", "parent_id") REFERENCES "public"."financial_category" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_category_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_financial_category_dre_group" CHECK ((dre_group)::text = ANY (ARRAY[('gross_revenue'::character varying)::text, ('deductions'::character varying)::text, ('cogs'::character varying)::text, ('operating_expenses'::character varying)::text, ('financial_income'::character varying)::text, ('financial_expenses'::character varying)::text, ('other'::character varying)::text])),
  CONSTRAINT "ck_financial_category_kind" CHECK ((kind)::text = ANY (ARRAY[('income'::character varying)::text, ('expense'::character varying)::text]))
);
-- Create index "ix_financial_category_parent_id" to table: "financial_category"
CREATE INDEX "ix_financial_category_parent_id" ON "public"."financial_category" ("tenant_id", "parent_id");
-- Create "payment_method" table
CREATE TABLE "public"."payment_method" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "name" character varying(255) NOT NULL,
  "kind" character varying(30) NOT NULL,
  "financial_account_id" uuid NULL,
  "fee_percent" numeric(7,4) NOT NULL DEFAULT 0,
  "days_to_settle" integer NOT NULL DEFAULT 0,
  "max_installments" smallint NOT NULL DEFAULT 1,
  "generates_receivable" boolean NOT NULL DEFAULT false,
  "allows_change" boolean NOT NULL DEFAULT false,
  "available_in_pos" boolean NOT NULL DEFAULT true,
  "sort_order" integer NOT NULL DEFAULT 0,
  "active" boolean NOT NULL DEFAULT true,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_payment_method" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_payment_method_financial_account_id" FOREIGN KEY ("tenant_id", "financial_account_id") REFERENCES "public"."financial_account" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_payment_method_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_payment_method_kind" CHECK ((kind)::text = ANY (ARRAY[('cash'::character varying)::text, ('pix'::character varying)::text, ('debit_card'::character varying)::text, ('credit_card'::character varying)::text, ('bank_slip'::character varying)::text, ('bank_transfer'::character varying)::text, ('store_credit'::character varying)::text, ('voucher'::character varying)::text, ('other'::character varying)::text]))
);
-- Create index "ix_payment_method_tenant_id_financial_account_id" to table: "payment_method"
CREATE INDEX "ix_payment_method_tenant_id_financial_account_id" ON "public"."payment_method" ("tenant_id", "financial_account_id");
-- Create "payment_term" table
CREATE TABLE "public"."payment_term" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "name" character varying(255) NOT NULL,
  "installments" jsonb NOT NULL DEFAULT '[]',
  "active" boolean NOT NULL DEFAULT true,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_payment_term" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_payment_term_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create "partner" table
CREATE TABLE "public"."partner" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "code" character varying(50) NULL,
  "person_type" character varying(20) NOT NULL,
  "document" character varying(14) NULL,
  "name" character varying(255) NOT NULL,
  "trade_name" character varying(255) NULL,
  "state_registration" character varying(30) NULL,
  "ie_indicator" character varying(20) NOT NULL DEFAULT 'non_contributor',
  "municipal_registration" character varying(30) NULL,
  "birth_date" date NULL,
  "email" character varying(255) NULL,
  "phone" character varying(20) NULL,
  "mobile" character varying(20) NULL,
  "whatsapp" character varying(20) NULL,
  "is_customer" boolean NOT NULL DEFAULT true,
  "is_supplier" boolean NOT NULL DEFAULT false,
  "credit_limit" numeric(15,2) NOT NULL DEFAULT 0,
  "default_payment_term_id" uuid NULL,
  "notes" character varying(5000) NULL,
  "tags" text[] NOT NULL DEFAULT '{}',
  "active" boolean NOT NULL DEFAULT true,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_partner" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_partner_default_payment_term_id" FOREIGN KEY ("tenant_id", "default_payment_term_id") REFERENCES "public"."payment_term" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_partner_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_partner_customer_or_supplier" CHECK (is_customer OR is_supplier),
  CONSTRAINT "ck_partner_ie_indicator" CHECK ((ie_indicator)::text = ANY (ARRAY[('contributor'::character varying)::text, ('exempt'::character varying)::text, ('non_contributor'::character varying)::text])),
  CONSTRAINT "ck_partner_person_type" CHECK ((person_type)::text = ANY (ARRAY[('individual'::character varying)::text, ('company'::character varying)::text]))
);
-- Create index "ix_partner_name" to table: "partner"
CREATE INDEX "ix_partner_name" ON "public"."partner" ("tenant_id", "name");
-- Create index "ix_partner_search_document" to table: "partner"
CREATE INDEX "ix_partner_search_document" ON "public"."partner" USING GIN ((public.search_text((document)::text)) public.gin_trgm_ops);
-- Create index "ix_partner_search_email" to table: "partner"
CREATE INDEX "ix_partner_search_email" ON "public"."partner" USING GIN ((public.search_text((email)::text)) public.gin_trgm_ops);
-- Create index "ix_partner_search_mobile" to table: "partner"
CREATE INDEX "ix_partner_search_mobile" ON "public"."partner" USING GIN ((public.search_text((mobile)::text)) public.gin_trgm_ops);
-- Create index "ix_partner_search_name" to table: "partner"
CREATE INDEX "ix_partner_search_name" ON "public"."partner" USING GIN ((public.search_text((name)::text)) public.gin_trgm_ops);
-- Create index "ix_partner_search_phone" to table: "partner"
CREATE INDEX "ix_partner_search_phone" ON "public"."partner" USING GIN ((public.search_text((phone)::text)) public.gin_trgm_ops);
-- Create index "ix_partner_search_trade_name" to table: "partner"
CREATE INDEX "ix_partner_search_trade_name" ON "public"."partner" USING GIN ((public.search_text((trade_name)::text)) public.gin_trgm_ops);
-- Create index "ix_partner_tenant_id_default_payment_term_id" to table: "partner"
CREATE INDEX "ix_partner_tenant_id_default_payment_term_id" ON "public"."partner" ("tenant_id", "default_payment_term_id");
-- Create index "uq_partner_document" to table: "partner"
CREATE UNIQUE INDEX "uq_partner_document" ON "public"."partner" ("tenant_id", "document");
-- Create "financial_title" table
CREATE TABLE "public"."financial_title" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "number" bigint NOT NULL,
  "code" character varying(30) NOT NULL,
  "kind" character varying(10) NOT NULL,
  "partner_id" uuid NULL,
  "description" character varying(255) NOT NULL,
  "category_id" uuid NOT NULL,
  "cost_center_id" uuid NULL,
  "store_id" uuid NULL,
  "issue_date" date NOT NULL,
  "competence_date" date NOT NULL,
  "total_amount" numeric(15,2) NOT NULL,
  "paid_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "status" character varying(10) NOT NULL DEFAULT 'open',
  "document_number" character varying(60) NULL,
  "source_type" character varying(20) NOT NULL DEFAULT 'manual',
  "source_id" uuid NULL,
  "notes" character varying(5000) NULL,
  "cancelled_at" timestamptz NULL,
  "cancel_reason" character varying(1000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_financial_title" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_financial_title_category_id" FOREIGN KEY ("tenant_id", "category_id") REFERENCES "public"."financial_category" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_title_cost_center_id" FOREIGN KEY ("tenant_id", "cost_center_id") REFERENCES "public"."cost_center" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_title_partner_id" FOREIGN KEY ("tenant_id", "partner_id") REFERENCES "public"."partner" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_title_store_id" FOREIGN KEY ("tenant_id", "store_id") REFERENCES "public"."store" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_title_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_financial_title_kind" CHECK ((kind)::text = ANY (ARRAY[('receivable'::character varying)::text, ('payable'::character varying)::text])),
  CONSTRAINT "ck_financial_title_status" CHECK ((status)::text = ANY (ARRAY[('open'::character varying)::text, ('partial'::character varying)::text, ('paid'::character varying)::text, ('cancelled'::character varying)::text]))
);
-- Create index "ix_financial_title_partner_id" to table: "financial_title"
CREATE INDEX "ix_financial_title_partner_id" ON "public"."financial_title" ("tenant_id", "partner_id");
-- Create index "ix_financial_title_search_code" to table: "financial_title"
CREATE INDEX "ix_financial_title_search_code" ON "public"."financial_title" USING GIN ((public.search_text((code)::text)) public.gin_trgm_ops);
-- Create index "ix_financial_title_search_description" to table: "financial_title"
CREATE INDEX "ix_financial_title_search_description" ON "public"."financial_title" USING GIN ((public.search_text((description)::text)) public.gin_trgm_ops);
-- Create index "ix_financial_title_search_document_number" to table: "financial_title"
CREATE INDEX "ix_financial_title_search_document_number" ON "public"."financial_title" USING GIN ((public.search_text((document_number)::text)) public.gin_trgm_ops);
-- Create index "ix_financial_title_source" to table: "financial_title"
CREATE INDEX "ix_financial_title_source" ON "public"."financial_title" ("tenant_id", "source_type", "source_id");
-- Create index "ix_financial_title_tenant_id_category_id" to table: "financial_title"
CREATE INDEX "ix_financial_title_tenant_id_category_id" ON "public"."financial_title" ("tenant_id", "category_id");
-- Create index "ix_financial_title_tenant_id_cost_center_id" to table: "financial_title"
CREATE INDEX "ix_financial_title_tenant_id_cost_center_id" ON "public"."financial_title" ("tenant_id", "cost_center_id");
-- Create index "ix_financial_title_tenant_id_store_id" to table: "financial_title"
CREATE INDEX "ix_financial_title_tenant_id_store_id" ON "public"."financial_title" ("tenant_id", "store_id");
-- Create index "uq_financial_title_number" to table: "financial_title"
CREATE UNIQUE INDEX "uq_financial_title_number" ON "public"."financial_title" ("tenant_id", "number");
-- Create "financial_installment" table
CREATE TABLE "public"."financial_installment" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "title_id" uuid NOT NULL,
  "installment_number" smallint NOT NULL,
  "installments_count" smallint NOT NULL,
  "due_date" date NOT NULL,
  "amount" numeric(15,2) NOT NULL,
  "paid_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "interest_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "fine_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "discount_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "fee_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "status" character varying(10) NOT NULL DEFAULT 'open',
  "payment_method_id" uuid NULL,
  "paid_at" date NULL,
  "bar_code" character varying(100) NULL,
  "pix_copy_paste" character varying(1000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_financial_installment" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "uq_financial_installment_title_id_number" UNIQUE ("tenant_id", "title_id", "installment_number") DEFERRABLE INITIALLY DEFERRED,
  CONSTRAINT "fk_financial_installment_payment_method_id" FOREIGN KEY ("tenant_id", "payment_method_id") REFERENCES "public"."payment_method" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_installment_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_financial_installment_title_id" FOREIGN KEY ("tenant_id", "title_id") REFERENCES "public"."financial_title" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_financial_installment_status" CHECK ((status)::text = ANY (ARRAY[('open'::character varying)::text, ('partial'::character varying)::text, ('paid'::character varying)::text, ('cancelled'::character varying)::text]))
);
-- Create index "ix_financial_installment_status_due_date" to table: "financial_installment"
CREATE INDEX "ix_financial_installment_status_due_date" ON "public"."financial_installment" ("tenant_id", "status", "due_date");
-- Create index "ix_financial_installment_tenant_id_payment_method_id" to table: "financial_installment"
CREATE INDEX "ix_financial_installment_tenant_id_payment_method_id" ON "public"."financial_installment" ("tenant_id", "payment_method_id");
-- Create index "ix_financial_installment_title_id" to table: "financial_installment"
CREATE INDEX "ix_financial_installment_title_id" ON "public"."financial_installment" ("tenant_id", "title_id");
-- Create "financial_transaction" table
CREATE TABLE "public"."financial_transaction" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "created_at" timestamptz NOT NULL,
  "created_by" uuid NULL,
  "account_id" uuid NOT NULL,
  "direction" character varying(6) NOT NULL,
  "amount" numeric(15,2) NOT NULL,
  "transaction_date" date NOT NULL,
  "description" character varying(255) NOT NULL,
  "category_id" uuid NULL,
  "cost_center_id" uuid NULL,
  "partner_id" uuid NULL,
  "installment_id" uuid NULL,
  "principal_amount" numeric(15,2) NULL,
  "interest_amount" numeric(15,2) NULL,
  "fine_amount" numeric(15,2) NULL,
  "discount_amount" numeric(15,2) NULL,
  "transfer_id" uuid NULL,
  "cash_session_id" uuid NULL,
  "kind" character varying(30) NOT NULL,
  "reversal_of" uuid NULL,
  "reversed_at" timestamptz NULL,
  "reconciled" boolean NOT NULL DEFAULT false,
  "balance_after" numeric(15,2) NOT NULL,
  CONSTRAINT "pk_financial_transaction" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_financial_transaction_account_id" FOREIGN KEY ("tenant_id", "account_id") REFERENCES "public"."financial_account" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_transaction_cash_session_id" FOREIGN KEY ("tenant_id", "cash_session_id") REFERENCES "public"."cash_session" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_transaction_category_id" FOREIGN KEY ("tenant_id", "category_id") REFERENCES "public"."financial_category" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_transaction_cost_center_id" FOREIGN KEY ("tenant_id", "cost_center_id") REFERENCES "public"."cost_center" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_transaction_installment_id" FOREIGN KEY ("tenant_id", "installment_id") REFERENCES "public"."financial_installment" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_transaction_partner_id" FOREIGN KEY ("tenant_id", "partner_id") REFERENCES "public"."partner" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_transaction_reversal_of" FOREIGN KEY ("tenant_id", "reversal_of") REFERENCES "public"."financial_transaction" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_transaction_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_financial_transaction_direction" CHECK ((direction)::text = ANY (ARRAY[('credit'::character varying)::text, ('debit'::character varying)::text])),
  CONSTRAINT "ck_financial_transaction_kind" CHECK ((kind)::text = ANY (ARRAY[('settlement'::character varying)::text, ('manual'::character varying)::text, ('transfer'::character varying)::text, ('cash_opening'::character varying)::text, ('cash_withdrawal'::character varying)::text, ('cash_supply'::character varying)::text, ('cash_closing_adjustment'::character varying)::text, ('fee'::character varying)::text, ('reversal'::character varying)::text]))
);
-- Create index "ix_financial_transaction_account_id_date" to table: "financial_transaction"
CREATE INDEX "ix_financial_transaction_account_id_date" ON "public"."financial_transaction" ("tenant_id", "account_id", "transaction_date" DESC);
-- Create index "ix_financial_transaction_cash_session_id" to table: "financial_transaction"
CREATE INDEX "ix_financial_transaction_cash_session_id" ON "public"."financial_transaction" ("tenant_id", "cash_session_id");
-- Create index "ix_financial_transaction_installment_id" to table: "financial_transaction"
CREATE INDEX "ix_financial_transaction_installment_id" ON "public"."financial_transaction" ("tenant_id", "installment_id");
-- Create index "ix_financial_transaction_tenant_id_category_id" to table: "financial_transaction"
CREATE INDEX "ix_financial_transaction_tenant_id_category_id" ON "public"."financial_transaction" ("tenant_id", "category_id");
-- Create index "ix_financial_transaction_tenant_id_cost_center_id" to table: "financial_transaction"
CREATE INDEX "ix_financial_transaction_tenant_id_cost_center_id" ON "public"."financial_transaction" ("tenant_id", "cost_center_id");
-- Create index "ix_financial_transaction_tenant_id_partner_id" to table: "financial_transaction"
CREATE INDEX "ix_financial_transaction_tenant_id_partner_id" ON "public"."financial_transaction" ("tenant_id", "partner_id");
-- Create index "ix_financial_transaction_tenant_id_reversal_of" to table: "financial_transaction"
CREATE INDEX "ix_financial_transaction_tenant_id_reversal_of" ON "public"."financial_transaction" ("tenant_id", "reversal_of");
-- Create index "ix_financial_transaction_transfer_id" to table: "financial_transaction"
CREATE INDEX "ix_financial_transaction_transfer_id" ON "public"."financial_transaction" ("tenant_id", "transfer_id");
-- Create "financial_transfer" table
CREATE TABLE "public"."financial_transfer" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "from_account_id" uuid NOT NULL,
  "to_account_id" uuid NOT NULL,
  "amount" numeric(15,2) NOT NULL,
  "transfer_date" date NOT NULL,
  "description" character varying(255) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_financial_transfer" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_financial_transfer_from_account_id" FOREIGN KEY ("tenant_id", "from_account_id") REFERENCES "public"."financial_account" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_financial_transfer_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_financial_transfer_to_account_id" FOREIGN KEY ("tenant_id", "to_account_id") REFERENCES "public"."financial_account" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_financial_transfer_accounts" CHECK (from_account_id <> to_account_id)
);
-- Create index "ix_financial_transfer_tenant_id_from_account_id" to table: "financial_transfer"
CREATE INDEX "ix_financial_transfer_tenant_id_from_account_id" ON "public"."financial_transfer" ("tenant_id", "from_account_id");
-- Create index "ix_financial_transfer_tenant_id_to_account_id" to table: "financial_transfer"
CREATE INDEX "ix_financial_transfer_tenant_id_to_account_id" ON "public"."financial_transfer" ("tenant_id", "to_account_id");
-- Create "product_category" table
CREATE TABLE "public"."product_category" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "parent_id" uuid NULL,
  "name" character varying(255) NOT NULL,
  "slug" character varying(255) NOT NULL,
  "description" character varying(5000) NULL,
  "image_path" character varying(500) NULL,
  "sort_order" integer NOT NULL DEFAULT 0,
  "active" boolean NOT NULL DEFAULT true,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_product_category" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_product_category_parent_id" FOREIGN KEY ("tenant_id", "parent_id") REFERENCES "public"."product_category" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_product_category_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_product_category_parent_id" to table: "product_category"
CREATE INDEX "ix_product_category_parent_id" ON "public"."product_category" ("tenant_id", "parent_id");
-- Create index "uq_product_category_slug" to table: "product_category"
CREATE UNIQUE INDEX "uq_product_category_slug" ON "public"."product_category" ("tenant_id", "slug");
-- Create "warehouse" table
CREATE TABLE "public"."warehouse" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "store_id" uuid NOT NULL,
  "code" character varying(20) NOT NULL,
  "name" character varying(255) NOT NULL,
  "is_default" boolean NOT NULL DEFAULT false,
  "allow_sale" boolean NOT NULL DEFAULT true,
  "active" boolean NOT NULL DEFAULT true,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_warehouse" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_warehouse_store_id" FOREIGN KEY ("tenant_id", "store_id") REFERENCES "public"."store" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_warehouse_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_warehouse_store_id" to table: "warehouse"
CREATE INDEX "ix_warehouse_store_id" ON "public"."warehouse" ("tenant_id", "store_id");
-- Create index "uq_warehouse_code" to table: "warehouse"
CREATE UNIQUE INDEX "uq_warehouse_code" ON "public"."warehouse" ("tenant_id", "code");
-- Create index "uq_warehouse_default" to table: "warehouse"
CREATE UNIQUE INDEX "uq_warehouse_default" ON "public"."warehouse" ("tenant_id", "store_id") WHERE is_default;
-- Create "inventory_count" table
CREATE TABLE "public"."inventory_count" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "number" bigint NOT NULL,
  "code" character varying(20) NOT NULL,
  "warehouse_id" uuid NOT NULL,
  "scope" character varying(20) NOT NULL DEFAULT 'full',
  "category_id" uuid NULL,
  "status" character varying(20) NOT NULL DEFAULT 'open',
  "started_at" timestamptz NULL,
  "closed_at" timestamptz NULL,
  "notes" character varying(5000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_inventory_count" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_inventory_count_category_id" FOREIGN KEY ("tenant_id", "category_id") REFERENCES "public"."product_category" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_inventory_count_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_inventory_count_warehouse_id" FOREIGN KEY ("tenant_id", "warehouse_id") REFERENCES "public"."warehouse" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_inventory_count_scope" CHECK ((scope)::text = ANY (ARRAY[('full'::character varying)::text, ('category'::character varying)::text, ('selected'::character varying)::text])),
  CONSTRAINT "ck_inventory_count_status" CHECK ((status)::text = ANY (ARRAY[('open'::character varying)::text, ('counting'::character varying)::text, ('closed'::character varying)::text, ('cancelled'::character varying)::text]))
);
-- Create index "ix_inventory_count_tenant_id_category_id" to table: "inventory_count"
CREATE INDEX "ix_inventory_count_tenant_id_category_id" ON "public"."inventory_count" ("tenant_id", "category_id");
-- Create index "ix_inventory_count_tenant_id_warehouse_id" to table: "inventory_count"
CREATE INDEX "ix_inventory_count_tenant_id_warehouse_id" ON "public"."inventory_count" ("tenant_id", "warehouse_id");
-- Create index "uq_inventory_count_number" to table: "inventory_count"
CREATE UNIQUE INDEX "uq_inventory_count_number" ON "public"."inventory_count" ("tenant_id", "number");
-- Create "unit" table
CREATE TABLE "public"."unit" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "code" character varying(10) NOT NULL,
  "description" character varying(255) NOT NULL,
  "decimals" smallint NOT NULL DEFAULT 0,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_unit" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_unit_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_unit_decimals" CHECK ((decimals >= 0) AND (decimals <= 4))
);
-- Create index "uq_unit_code" to table: "unit"
CREATE UNIQUE INDEX "uq_unit_code" ON "public"."unit" ("tenant_id", "code");
-- Create "product" table
CREATE TABLE "public"."product" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "kind" character varying(20) NOT NULL DEFAULT 'product',
  "sku" character varying(60) NOT NULL,
  "barcode" character varying(14) NULL,
  "name" character varying(255) NOT NULL,
  "description" character varying(5000) NULL,
  "category_id" uuid NULL,
  "brand_id" uuid NULL,
  "unit_id" uuid NOT NULL,
  "image_path" character varying(500) NULL,
  "cost_price" numeric(15,4) NOT NULL DEFAULT 0,
  "average_cost" numeric(15,4) NOT NULL DEFAULT 0,
  "sale_price" numeric(15,2) NOT NULL DEFAULT 0,
  "promo_price" numeric(15,2) NULL,
  "promo_starts_at" timestamptz NULL,
  "promo_ends_at" timestamptz NULL,
  "markup_percent" numeric(7,4) NULL,
  "controls_stock" boolean NOT NULL DEFAULT true,
  "min_stock" numeric(15,4) NOT NULL DEFAULT 0,
  "max_stock" numeric(15,4) NULL,
  "weight_kg" numeric(15,4) NULL,
  "width_cm" numeric(10,2) NULL,
  "height_cm" numeric(10,2) NULL,
  "depth_cm" numeric(10,2) NULL,
  "location" character varying(100) NULL,
  "ncm" character varying(8) NULL,
  "cest" character varying(7) NULL,
  "cfop_default" character varying(4) NULL,
  "origin" smallint NOT NULL DEFAULT 0,
  "cst_csosn" character varying(4) NULL,
  "service_code" character varying(10) NULL,
  "warranty_days" integer NULL,
  "allow_fraction" boolean NOT NULL DEFAULT false,
  "tags" text[] NOT NULL DEFAULT '{}',
  "active" boolean NOT NULL DEFAULT true,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_product" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_product_brand_id" FOREIGN KEY ("tenant_id", "brand_id") REFERENCES "public"."brand" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_product_category_id" FOREIGN KEY ("tenant_id", "category_id") REFERENCES "public"."product_category" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_product_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_product_unit_id" FOREIGN KEY ("tenant_id", "unit_id") REFERENCES "public"."unit" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_product_kind" CHECK ((kind)::text = ANY (ARRAY[('product'::character varying)::text, ('service'::character varying)::text])),
  CONSTRAINT "ck_product_origin" CHECK ((origin >= 0) AND (origin <= 8)),
  CONSTRAINT "ck_product_warranty_days" CHECK (warranty_days >= 0)
);
-- Create index "ix_product_category_id" to table: "product"
CREATE INDEX "ix_product_category_id" ON "public"."product" ("tenant_id", "category_id");
-- Create index "ix_product_name" to table: "product"
CREATE INDEX "ix_product_name" ON "public"."product" ("tenant_id", "name");
-- Create index "ix_product_search_barcode" to table: "product"
CREATE INDEX "ix_product_search_barcode" ON "public"."product" USING GIN ((public.search_text((barcode)::text)) public.gin_trgm_ops);
-- Create index "ix_product_search_name" to table: "product"
CREATE INDEX "ix_product_search_name" ON "public"."product" USING GIN ((public.search_text((name)::text)) public.gin_trgm_ops);
-- Create index "ix_product_search_sku" to table: "product"
CREATE INDEX "ix_product_search_sku" ON "public"."product" USING GIN ((public.search_text((sku)::text)) public.gin_trgm_ops);
-- Create index "ix_product_tenant_id_brand_id" to table: "product"
CREATE INDEX "ix_product_tenant_id_brand_id" ON "public"."product" ("tenant_id", "brand_id");
-- Create index "ix_product_tenant_id_unit_id" to table: "product"
CREATE INDEX "ix_product_tenant_id_unit_id" ON "public"."product" ("tenant_id", "unit_id");
-- Create index "uq_product_barcode" to table: "product"
CREATE UNIQUE INDEX "uq_product_barcode" ON "public"."product" ("tenant_id", "barcode");
-- Create index "uq_product_sku" to table: "product"
CREATE UNIQUE INDEX "uq_product_sku" ON "public"."product" ("tenant_id", "sku");
-- Create "inventory_count_item" table
CREATE TABLE "public"."inventory_count_item" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "inventory_count_id" uuid NOT NULL,
  "product_id" uuid NOT NULL,
  "expected_quantity" numeric(15,4) NULL,
  "counted_quantity" numeric(15,4) NULL,
  "counted_by" uuid NULL,
  "counted_at" timestamptz NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_inventory_count_item" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_inventory_count_item_inventory_count_id" FOREIGN KEY ("tenant_id", "inventory_count_id") REFERENCES "public"."inventory_count" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_inventory_count_item_product_id" FOREIGN KEY ("tenant_id", "product_id") REFERENCES "public"."product" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_inventory_count_item_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_inventory_count_item_inventory_count_id" to table: "inventory_count_item"
CREATE INDEX "ix_inventory_count_item_inventory_count_id" ON "public"."inventory_count_item" ("tenant_id", "inventory_count_id");
-- Create index "ix_inventory_count_item_tenant_id_product_id" to table: "inventory_count_item"
CREATE INDEX "ix_inventory_count_item_tenant_id_product_id" ON "public"."inventory_count_item" ("tenant_id", "product_id");
-- Create index "uq_inventory_count_item_count_product" to table: "inventory_count_item"
CREATE UNIQUE INDEX "uq_inventory_count_item_count_product" ON "public"."inventory_count_item" ("tenant_id", "inventory_count_id", "product_id");
-- Create "invitation" table
CREATE TABLE "public"."invitation" (
  "id" uuid NOT NULL,
  "company_id" character varying(14) NOT NULL,
  "email" character varying(255) NOT NULL,
  "name" character varying(255) NULL,
  "role_ids" uuid[] NOT NULL DEFAULT '{}',
  "store_ids" uuid[] NOT NULL DEFAULT '{}',
  "token_hash" character varying(64) NOT NULL,
  "status" character varying(20) NOT NULL DEFAULT 'pending',
  "expires_at" timestamptz NOT NULL,
  "accepted_at" timestamptz NULL,
  "accepted_user_id" uuid NULL,
  "created_at" timestamptz NOT NULL,
  "created_by" uuid NULL,
  CONSTRAINT "pk_invitation" PRIMARY KEY ("id"),
  CONSTRAINT "fk_invitation_company_id" FOREIGN KEY ("company_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_invitation_status" CHECK ((status)::text = ANY (ARRAY[('pending'::character varying)::text, ('accepted'::character varying)::text, ('revoked'::character varying)::text, ('expired'::character varying)::text]))
);
-- Create index "uq_invitation_pending" to table: "invitation"
CREATE UNIQUE INDEX "uq_invitation_pending" ON "public"."invitation" ("company_id", "email") WHERE ((status)::text = 'pending'::text);
-- Create index "uq_invitation_token_hash" to table: "invitation"
CREATE UNIQUE INDEX "uq_invitation_token_hash" ON "public"."invitation" ("token_hash");
-- Create "membership" table
CREATE TABLE "public"."membership" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "user_id" uuid NOT NULL,
  "status" character varying(20) NOT NULL DEFAULT 'active',
  "is_owner" boolean NOT NULL DEFAULT false,
  "job_title" character varying(255) NULL,
  "commission_percent" numeric(7,4) NOT NULL DEFAULT 0,
  "default_store_id" uuid NULL,
  "joined_at" timestamptz NOT NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_membership" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_membership_default_store_id" FOREIGN KEY ("tenant_id", "default_store_id") REFERENCES "public"."store" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_membership_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_membership_status" CHECK ((status)::text = ANY (ARRAY[('active'::character varying)::text, ('suspended'::character varying)::text]))
);
-- Create index "ix_membership_tenant_id_default_store_id" to table: "membership"
CREATE INDEX "ix_membership_tenant_id_default_store_id" ON "public"."membership" ("tenant_id", "default_store_id");
-- Create index "uq_membership_user_id" to table: "membership"
CREATE UNIQUE INDEX "uq_membership_user_id" ON "public"."membership" ("tenant_id", "user_id");
-- Create "role" table
CREATE TABLE "public"."role" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "code" character varying(50) NOT NULL,
  "name" character varying(255) NOT NULL,
  "description" character varying(1000) NULL,
  "is_system" boolean NOT NULL DEFAULT false,
  "permission_codes" text[] NOT NULL DEFAULT '{}',
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_role" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_role_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "uq_role_code" to table: "role"
CREATE UNIQUE INDEX "uq_role_code" ON "public"."role" ("tenant_id", "code");
-- Create "membership_role" table
CREATE TABLE "public"."membership_role" (
  "tenant_id" character varying(14) NOT NULL,
  "membership_id" uuid NOT NULL,
  "role_id" uuid NOT NULL,
  CONSTRAINT "pk_membership_role" PRIMARY KEY ("tenant_id", "membership_id", "role_id"),
  CONSTRAINT "fk_membership_role_membership_id" FOREIGN KEY ("tenant_id", "membership_id") REFERENCES "public"."membership" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_membership_role_role_id" FOREIGN KEY ("tenant_id", "role_id") REFERENCES "public"."role" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_membership_role_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_membership_role_role_id" to table: "membership_role"
CREATE INDEX "ix_membership_role_role_id" ON "public"."membership_role" ("tenant_id", "role_id");
-- Create "membership_store" table
CREATE TABLE "public"."membership_store" (
  "tenant_id" character varying(14) NOT NULL,
  "membership_id" uuid NOT NULL,
  "store_id" uuid NOT NULL,
  CONSTRAINT "pk_membership_store" PRIMARY KEY ("tenant_id", "membership_id", "store_id"),
  CONSTRAINT "fk_membership_store_membership_id" FOREIGN KEY ("tenant_id", "membership_id") REFERENCES "public"."membership" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_membership_store_store_id" FOREIGN KEY ("tenant_id", "store_id") REFERENCES "public"."store" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_membership_store_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_membership_store_store_id" to table: "membership_store"
CREATE INDEX "ix_membership_store_store_id" ON "public"."membership_store" ("tenant_id", "store_id");
-- Create "partner_address" table
CREATE TABLE "public"."partner_address" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "partner_id" uuid NOT NULL,
  "kind" character varying(20) NOT NULL DEFAULT 'main',
  "zip_code" character varying(8) NULL,
  "street" character varying(255) NOT NULL,
  "number" character varying(20) NULL,
  "complement" character varying(255) NULL,
  "district" character varying(255) NULL,
  "city" character varying(255) NOT NULL,
  "city_ibge_code" character varying(7) NULL,
  "state" character varying(2) NOT NULL,
  "country" character varying(2) NOT NULL DEFAULT 'BR',
  "is_default" boolean NOT NULL DEFAULT false,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_partner_address" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_partner_address_partner_id" FOREIGN KEY ("tenant_id", "partner_id") REFERENCES "public"."partner" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_partner_address_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_partner_address_kind" CHECK ((kind)::text = ANY (ARRAY[('main'::character varying)::text, ('billing'::character varying)::text, ('shipping'::character varying)::text, ('other'::character varying)::text]))
);
-- Create index "ix_partner_address_partner_id" to table: "partner_address"
CREATE INDEX "ix_partner_address_partner_id" ON "public"."partner_address" ("tenant_id", "partner_id");
-- Create "partner_contact" table
CREATE TABLE "public"."partner_contact" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "partner_id" uuid NOT NULL,
  "name" character varying(255) NOT NULL,
  "role" character varying(255) NULL,
  "email" character varying(255) NULL,
  "phone" character varying(20) NULL,
  "notes" character varying(5000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_partner_contact" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_partner_contact_partner_id" FOREIGN KEY ("tenant_id", "partner_id") REFERENCES "public"."partner" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_partner_contact_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_partner_contact_partner_id" to table: "partner_contact"
CREATE INDEX "ix_partner_contact_partner_id" ON "public"."partner_contact" ("tenant_id", "partner_id");
-- Create "password_reset_token" table
CREATE TABLE "public"."password_reset_token" (
  "id" uuid NOT NULL,
  "user_id" uuid NOT NULL,
  "token_hash" character varying(64) NOT NULL,
  "expires_at" timestamptz NOT NULL,
  "used_at" timestamptz NULL,
  "ip" character varying(45) NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_password_reset_token" PRIMARY KEY ("id"),
  CONSTRAINT "fk_password_reset_token_user_id" FOREIGN KEY ("user_id") REFERENCES "public"."custom_user" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION
);
-- Create index "ix_password_reset_token_user_id" to table: "password_reset_token"
CREATE INDEX "ix_password_reset_token_user_id" ON "public"."password_reset_token" ("user_id");
-- Create index "uq_password_reset_token_token_hash" to table: "password_reset_token"
CREATE UNIQUE INDEX "uq_password_reset_token_token_hash" ON "public"."password_reset_token" ("token_hash");
-- Create "product_image" table
CREATE TABLE "public"."product_image" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "product_id" uuid NOT NULL,
  "path" character varying(500) NULL,
  "alt_text" character varying(255) NULL,
  "sort_order" integer NOT NULL DEFAULT 0,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_product_image" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_product_image_product_id" FOREIGN KEY ("tenant_id", "product_id") REFERENCES "public"."product" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_product_image_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_product_image_product_id" to table: "product_image"
CREATE INDEX "ix_product_image_product_id" ON "public"."product_image" ("tenant_id", "product_id");
-- Create "purchase_order" table
CREATE TABLE "public"."purchase_order" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "number" bigint NOT NULL,
  "code" character varying(30) NOT NULL,
  "supplier_id" uuid NOT NULL,
  "store_id" uuid NOT NULL,
  "warehouse_id" uuid NOT NULL,
  "status" character varying(20) NOT NULL DEFAULT 'draft',
  "issue_date" date NOT NULL,
  "expected_date" date NULL,
  "payment_term_id" uuid NULL,
  "subtotal" numeric(15,2) NOT NULL DEFAULT 0,
  "discount_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "freight_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "other_costs" numeric(15,2) NOT NULL DEFAULT 0,
  "total" numeric(15,2) NOT NULL DEFAULT 0,
  "notes" character varying(5000) NULL,
  "internal_notes" character varying(5000) NULL,
  "sent_at" timestamptz NULL,
  "cancelled_at" timestamptz NULL,
  "cancel_reason" character varying(1000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_purchase_order" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_purchase_order_payment_term_id" FOREIGN KEY ("tenant_id", "payment_term_id") REFERENCES "public"."payment_term" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_purchase_order_store_id" FOREIGN KEY ("tenant_id", "store_id") REFERENCES "public"."store" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_purchase_order_supplier_id" FOREIGN KEY ("tenant_id", "supplier_id") REFERENCES "public"."partner" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_purchase_order_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_purchase_order_warehouse_id" FOREIGN KEY ("tenant_id", "warehouse_id") REFERENCES "public"."warehouse" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_purchase_order_status" CHECK ((status)::text = ANY (ARRAY[('draft'::character varying)::text, ('sent'::character varying)::text, ('partially_received'::character varying)::text, ('received'::character varying)::text, ('cancelled'::character varying)::text]))
);
-- Create index "ix_purchase_order_supplier_id" to table: "purchase_order"
CREATE INDEX "ix_purchase_order_supplier_id" ON "public"."purchase_order" ("tenant_id", "supplier_id");
-- Create index "ix_purchase_order_tenant_id_payment_term_id" to table: "purchase_order"
CREATE INDEX "ix_purchase_order_tenant_id_payment_term_id" ON "public"."purchase_order" ("tenant_id", "payment_term_id");
-- Create index "ix_purchase_order_tenant_id_store_id" to table: "purchase_order"
CREATE INDEX "ix_purchase_order_tenant_id_store_id" ON "public"."purchase_order" ("tenant_id", "store_id");
-- Create index "ix_purchase_order_tenant_id_warehouse_id" to table: "purchase_order"
CREATE INDEX "ix_purchase_order_tenant_id_warehouse_id" ON "public"."purchase_order" ("tenant_id", "warehouse_id");
-- Create index "uq_purchase_order_number" to table: "purchase_order"
CREATE UNIQUE INDEX "uq_purchase_order_number" ON "public"."purchase_order" ("tenant_id", "number");
-- Create "purchase_order_item" table
CREATE TABLE "public"."purchase_order_item" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "purchase_order_id" uuid NOT NULL,
  "line" smallint NOT NULL,
  "product_id" uuid NOT NULL,
  "description" character varying(255) NOT NULL,
  "supplier_sku" character varying(60) NULL,
  "quantity" numeric(15,4) NOT NULL,
  "received_quantity" numeric(15,4) NOT NULL DEFAULT 0,
  "unit_cost" numeric(15,4) NOT NULL,
  "discount_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "total" numeric(15,2) NOT NULL DEFAULT 0,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_purchase_order_item" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_purchase_order_item_product_id" FOREIGN KEY ("tenant_id", "product_id") REFERENCES "public"."product" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_purchase_order_item_purchase_order_id" FOREIGN KEY ("tenant_id", "purchase_order_id") REFERENCES "public"."purchase_order" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_purchase_order_item_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_purchase_order_item_purchase_order_id" to table: "purchase_order_item"
CREATE INDEX "ix_purchase_order_item_purchase_order_id" ON "public"."purchase_order_item" ("tenant_id", "purchase_order_id");
-- Create index "ix_purchase_order_item_tenant_id_product_id" to table: "purchase_order_item"
CREATE INDEX "ix_purchase_order_item_tenant_id_product_id" ON "public"."purchase_order_item" ("tenant_id", "product_id");
-- Create "purchase_receipt" table
CREATE TABLE "public"."purchase_receipt" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "number" bigint NOT NULL,
  "code" character varying(30) NOT NULL,
  "purchase_order_id" uuid NULL,
  "supplier_id" uuid NOT NULL,
  "warehouse_id" uuid NOT NULL,
  "status" character varying(20) NOT NULL DEFAULT 'draft',
  "invoice_number" character varying(20) NULL,
  "invoice_series" character varying(5) NULL,
  "invoice_key" character varying(44) NULL,
  "invoice_date" date NULL,
  "received_at" timestamptz NULL,
  "subtotal" numeric(15,2) NOT NULL DEFAULT 0,
  "discount_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "freight_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "other_costs" numeric(15,2) NOT NULL DEFAULT 0,
  "total" numeric(15,2) NOT NULL DEFAULT 0,
  "generate_payable" boolean NOT NULL DEFAULT true,
  "payment_term_id" uuid NULL,
  "financial_category_id" uuid NULL,
  "notes" character varying(5000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_purchase_receipt" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_purchase_receipt_financial_category_id" FOREIGN KEY ("tenant_id", "financial_category_id") REFERENCES "public"."financial_category" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_purchase_receipt_payment_term_id" FOREIGN KEY ("tenant_id", "payment_term_id") REFERENCES "public"."payment_term" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_purchase_receipt_purchase_order_id" FOREIGN KEY ("tenant_id", "purchase_order_id") REFERENCES "public"."purchase_order" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_purchase_receipt_supplier_id" FOREIGN KEY ("tenant_id", "supplier_id") REFERENCES "public"."partner" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_purchase_receipt_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_purchase_receipt_warehouse_id" FOREIGN KEY ("tenant_id", "warehouse_id") REFERENCES "public"."warehouse" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_purchase_receipt_status" CHECK ((status)::text = ANY (ARRAY[('draft'::character varying)::text, ('confirmed'::character varying)::text, ('cancelled'::character varying)::text]))
);
-- Create index "ix_purchase_receipt_purchase_order_id" to table: "purchase_receipt"
CREATE INDEX "ix_purchase_receipt_purchase_order_id" ON "public"."purchase_receipt" ("tenant_id", "purchase_order_id");
-- Create index "ix_purchase_receipt_tenant_id_financial_category_id" to table: "purchase_receipt"
CREATE INDEX "ix_purchase_receipt_tenant_id_financial_category_id" ON "public"."purchase_receipt" ("tenant_id", "financial_category_id");
-- Create index "ix_purchase_receipt_tenant_id_payment_term_id" to table: "purchase_receipt"
CREATE INDEX "ix_purchase_receipt_tenant_id_payment_term_id" ON "public"."purchase_receipt" ("tenant_id", "payment_term_id");
-- Create index "ix_purchase_receipt_tenant_id_supplier_id" to table: "purchase_receipt"
CREATE INDEX "ix_purchase_receipt_tenant_id_supplier_id" ON "public"."purchase_receipt" ("tenant_id", "supplier_id");
-- Create index "ix_purchase_receipt_tenant_id_warehouse_id" to table: "purchase_receipt"
CREATE INDEX "ix_purchase_receipt_tenant_id_warehouse_id" ON "public"."purchase_receipt" ("tenant_id", "warehouse_id");
-- Create index "uq_purchase_receipt_invoice_key" to table: "purchase_receipt"
CREATE UNIQUE INDEX "uq_purchase_receipt_invoice_key" ON "public"."purchase_receipt" ("tenant_id", "invoice_key") WHERE ((invoice_key IS NOT NULL) AND ((status)::text <> 'cancelled'::text));
-- Create index "uq_purchase_receipt_number" to table: "purchase_receipt"
CREATE UNIQUE INDEX "uq_purchase_receipt_number" ON "public"."purchase_receipt" ("tenant_id", "number");
-- Create "purchase_receipt_item" table
CREATE TABLE "public"."purchase_receipt_item" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "receipt_id" uuid NOT NULL,
  "purchase_order_item_id" uuid NULL,
  "product_id" uuid NOT NULL,
  "description" character varying(255) NOT NULL,
  "quantity" numeric(15,4) NOT NULL,
  "unit_cost" numeric(15,4) NOT NULL,
  "discount_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "apportioned_costs" numeric(15,2) NOT NULL DEFAULT 0,
  "total" numeric(15,2) NOT NULL DEFAULT 0,
  "update_sale_price" boolean NOT NULL DEFAULT false,
  "new_sale_price" numeric(15,2) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_purchase_receipt_item" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_purchase_receipt_item_product_id" FOREIGN KEY ("tenant_id", "product_id") REFERENCES "public"."product" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_purchase_receipt_item_purchase_order_item_id" FOREIGN KEY ("tenant_id", "purchase_order_item_id") REFERENCES "public"."purchase_order_item" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_purchase_receipt_item_receipt_id" FOREIGN KEY ("tenant_id", "receipt_id") REFERENCES "public"."purchase_receipt" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_purchase_receipt_item_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_purchase_receipt_item_receipt_id" to table: "purchase_receipt_item"
CREATE INDEX "ix_purchase_receipt_item_receipt_id" ON "public"."purchase_receipt_item" ("tenant_id", "receipt_id");
-- Create index "ix_purchase_receipt_item_tenant_id_product_id" to table: "purchase_receipt_item"
CREATE INDEX "ix_purchase_receipt_item_tenant_id_product_id" ON "public"."purchase_receipt_item" ("tenant_id", "product_id");
-- Create index "ix_purchase_receipt_item_tenant_id_purchase_order_item_id" to table: "purchase_receipt_item"
CREATE INDEX "ix_purchase_receipt_item_tenant_id_purchase_order_item_id" ON "public"."purchase_receipt_item" ("tenant_id", "purchase_order_item_id");
-- Create "refresh_token" table
CREATE TABLE "public"."refresh_token" (
  "id" uuid NOT NULL,
  "user_id" uuid NOT NULL,
  "company_id" character varying(14) NOT NULL,
  "family_id" uuid NOT NULL,
  "token_hash" character varying(64) NOT NULL,
  "expires_at" timestamptz NOT NULL,
  "revoked_at" timestamptz NULL,
  "replaced_by" uuid NULL,
  "user_agent" character varying(500) NULL,
  "ip" character varying(45) NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_refresh_token" PRIMARY KEY ("id"),
  CONSTRAINT "fk_refresh_token_company_id" FOREIGN KEY ("company_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_refresh_token_user_id" FOREIGN KEY ("user_id") REFERENCES "public"."custom_user" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION
);
-- Create index "ix_refresh_token_company_id" to table: "refresh_token"
CREATE INDEX "ix_refresh_token_company_id" ON "public"."refresh_token" ("company_id");
-- Create index "ix_refresh_token_family_id" to table: "refresh_token"
CREATE INDEX "ix_refresh_token_family_id" ON "public"."refresh_token" ("family_id");
-- Create index "ix_refresh_token_user_id" to table: "refresh_token"
CREATE INDEX "ix_refresh_token_user_id" ON "public"."refresh_token" ("user_id") WHERE (revoked_at IS NULL);
-- Create index "uq_refresh_token_token_hash" to table: "refresh_token"
CREATE UNIQUE INDEX "uq_refresh_token_token_hash" ON "public"."refresh_token" ("token_hash");
-- Create "sales_order" table
CREATE TABLE "public"."sales_order" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "number" bigint NOT NULL,
  "code" character varying(30) NOT NULL,
  "channel" character varying(10) NOT NULL DEFAULT 'counter',
  "status" character varying(20) NOT NULL DEFAULT 'draft',
  "customer_id" uuid NULL,
  "customer_name" character varying(255) NULL,
  "customer_document" character varying(14) NULL,
  "store_id" uuid NOT NULL,
  "warehouse_id" uuid NOT NULL,
  "seller_id" uuid NULL,
  "cash_session_id" uuid NULL,
  "service_order_id" uuid NULL,
  "issue_date" date NOT NULL,
  "valid_until" date NULL,
  "delivery_date" date NULL,
  "payment_term_id" uuid NULL,
  "subtotal" numeric(15,2) NOT NULL DEFAULT 0,
  "discount_percent" numeric(7,4) NOT NULL DEFAULT 0,
  "general_discount_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "discount_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "freight_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "other_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "total" numeric(15,2) NOT NULL DEFAULT 0,
  "total_cost" numeric(15,2) NOT NULL DEFAULT 0,
  "paid_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "change_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "shipping_address" jsonb NULL,
  "notes" character varying(5000) NULL,
  "internal_notes" character varying(5000) NULL,
  "approved_discount_by" uuid NULL,
  "confirmed_at" timestamptz NULL,
  "completed_at" timestamptz NULL,
  "cancelled_at" timestamptz NULL,
  "cancel_reason" character varying(1000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_sales_order" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_sales_order_cash_session_id" FOREIGN KEY ("tenant_id", "cash_session_id") REFERENCES "public"."cash_session" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_sales_order_customer_id" FOREIGN KEY ("tenant_id", "customer_id") REFERENCES "public"."partner" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_sales_order_payment_term_id" FOREIGN KEY ("tenant_id", "payment_term_id") REFERENCES "public"."payment_term" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_sales_order_store_id" FOREIGN KEY ("tenant_id", "store_id") REFERENCES "public"."store" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_sales_order_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_sales_order_warehouse_id" FOREIGN KEY ("tenant_id", "warehouse_id") REFERENCES "public"."warehouse" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_sales_order_channel" CHECK ((channel)::text = ANY (ARRAY[('counter'::character varying)::text, ('pos'::character varying)::text, ('mobile'::character varying)::text, ('phone'::character varying)::text, ('online'::character varying)::text, ('field'::character varying)::text])),
  CONSTRAINT "ck_sales_order_status" CHECK ((status)::text = ANY (ARRAY[('draft'::character varying)::text, ('quote'::character varying)::text, ('confirmed'::character varying)::text, ('completed'::character varying)::text, ('cancelled'::character varying)::text, ('expired'::character varying)::text]))
);
-- Create index "ix_sales_order_cash_session_id" to table: "sales_order"
CREATE INDEX "ix_sales_order_cash_session_id" ON "public"."sales_order" ("tenant_id", "cash_session_id");
-- Create index "ix_sales_order_customer_id" to table: "sales_order"
CREATE INDEX "ix_sales_order_customer_id" ON "public"."sales_order" ("tenant_id", "customer_id");
-- Create index "ix_sales_order_issue_date" to table: "sales_order"
CREATE INDEX "ix_sales_order_issue_date" ON "public"."sales_order" ("tenant_id", "issue_date" DESC);
-- Create index "ix_sales_order_search_code" to table: "sales_order"
CREATE INDEX "ix_sales_order_search_code" ON "public"."sales_order" USING GIN ((public.search_text((code)::text)) public.gin_trgm_ops);
-- Create index "ix_sales_order_search_customer_document" to table: "sales_order"
CREATE INDEX "ix_sales_order_search_customer_document" ON "public"."sales_order" USING GIN ((public.search_text((customer_document)::text)) public.gin_trgm_ops);
-- Create index "ix_sales_order_search_customer_name" to table: "sales_order"
CREATE INDEX "ix_sales_order_search_customer_name" ON "public"."sales_order" USING GIN ((public.search_text((customer_name)::text)) public.gin_trgm_ops);
-- Create index "ix_sales_order_seller_id" to table: "sales_order"
CREATE INDEX "ix_sales_order_seller_id" ON "public"."sales_order" ("tenant_id", "seller_id");
-- Create index "ix_sales_order_status" to table: "sales_order"
CREATE INDEX "ix_sales_order_status" ON "public"."sales_order" ("tenant_id", "status");
-- Create index "ix_sales_order_tenant_id_payment_term_id" to table: "sales_order"
CREATE INDEX "ix_sales_order_tenant_id_payment_term_id" ON "public"."sales_order" ("tenant_id", "payment_term_id");
-- Create index "ix_sales_order_tenant_id_store_id" to table: "sales_order"
CREATE INDEX "ix_sales_order_tenant_id_store_id" ON "public"."sales_order" ("tenant_id", "store_id");
-- Create index "ix_sales_order_tenant_id_warehouse_id" to table: "sales_order"
CREATE INDEX "ix_sales_order_tenant_id_warehouse_id" ON "public"."sales_order" ("tenant_id", "warehouse_id");
-- Create index "uq_sales_order_number" to table: "sales_order"
CREATE UNIQUE INDEX "uq_sales_order_number" ON "public"."sales_order" ("tenant_id", "number");
-- Create "sales_order_item" table
CREATE TABLE "public"."sales_order_item" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "sales_order_id" uuid NOT NULL,
  "line" smallint NOT NULL,
  "product_id" uuid NOT NULL,
  "description" character varying(255) NOT NULL,
  "unit_code" character varying(10) NULL,
  "quantity" numeric(15,4) NOT NULL,
  "unit_price" numeric(15,2) NOT NULL,
  "discount_percent" numeric(7,4) NOT NULL DEFAULT 0,
  "discount_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "apportioned_discount" numeric(15,2) NOT NULL DEFAULT 0,
  "total" numeric(15,2) NOT NULL DEFAULT 0,
  "unit_cost" numeric(15,4) NOT NULL DEFAULT 0,
  "commission_percent" numeric(7,4) NOT NULL DEFAULT 0,
  "notes" character varying(5000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_sales_order_item" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_sales_order_item_product_id" FOREIGN KEY ("tenant_id", "product_id") REFERENCES "public"."product" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_sales_order_item_sales_order_id" FOREIGN KEY ("tenant_id", "sales_order_id") REFERENCES "public"."sales_order" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_sales_order_item_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_sales_order_item_product_id" to table: "sales_order_item"
CREATE INDEX "ix_sales_order_item_product_id" ON "public"."sales_order_item" ("tenant_id", "product_id");
-- Create index "ix_sales_order_item_sales_order_id" to table: "sales_order_item"
CREATE INDEX "ix_sales_order_item_sales_order_id" ON "public"."sales_order_item" ("tenant_id", "sales_order_id");
-- Create "sales_order_payment" table
CREATE TABLE "public"."sales_order_payment" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "sales_order_id" uuid NOT NULL,
  "payment_method_id" uuid NOT NULL,
  "amount" numeric(15,2) NOT NULL,
  "installments" smallint NOT NULL DEFAULT 1,
  "received_amount" numeric(15,2) NULL,
  "authorization_code" character varying(60) NULL,
  "card_brand" character varying(30) NULL,
  "pix_txid" character varying(100) NULL,
  "first_due_date" date NULL,
  "notes" character varying(1000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_sales_order_payment" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_sales_order_payment_payment_method_id" FOREIGN KEY ("tenant_id", "payment_method_id") REFERENCES "public"."payment_method" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_sales_order_payment_sales_order_id" FOREIGN KEY ("tenant_id", "sales_order_id") REFERENCES "public"."sales_order" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_sales_order_payment_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_sales_order_payment_sales_order_id" to table: "sales_order_payment"
CREATE INDEX "ix_sales_order_payment_sales_order_id" ON "public"."sales_order_payment" ("tenant_id", "sales_order_id");
-- Create index "ix_sales_order_payment_tenant_id_payment_method_id" to table: "sales_order_payment"
CREATE INDEX "ix_sales_order_payment_tenant_id_payment_method_id" ON "public"."sales_order_payment" ("tenant_id", "payment_method_id");
-- Create "service_order" table
CREATE TABLE "public"."service_order" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "number" bigint NOT NULL,
  "code" character varying(30) NOT NULL,
  "status" character varying(20) NOT NULL DEFAULT 'open',
  "priority" character varying(10) NOT NULL DEFAULT 'normal',
  "customer_id" uuid NOT NULL,
  "contact_name" character varying(255) NULL,
  "contact_phone" character varying(20) NULL,
  "store_id" uuid NOT NULL,
  "warehouse_id" uuid NOT NULL,
  "technician_id" uuid NULL,
  "attendant_id" uuid NULL,
  "service_location" character varying(10) NOT NULL DEFAULT 'in_store',
  "service_address" jsonb NULL,
  "opened_at" timestamptz NOT NULL,
  "promised_at" timestamptz NULL,
  "started_at" timestamptz NULL,
  "completed_at" timestamptz NULL,
  "delivered_at" timestamptz NULL,
  "cancelled_at" timestamptz NULL,
  "cancel_reason" character varying(1000) NULL,
  "reported_issue" character varying(5000) NOT NULL,
  "diagnosis" character varying(5000) NULL,
  "solution" character varying(5000) NULL,
  "internal_notes" character varying(5000) NULL,
  "customer_notes" character varying(5000) NULL,
  "approval_status" character varying(10) NULL,
  "approved_at" timestamptz NULL,
  "approved_by_name" character varying(255) NULL,
  "approval_channel" character varying(20) NULL,
  "warranty_days" integer NOT NULL DEFAULT 90,
  "warranty_until" date NULL,
  "subtotal_products" numeric(15,2) NOT NULL DEFAULT 0,
  "subtotal_services" numeric(15,2) NOT NULL DEFAULT 0,
  "discount_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "other_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "total" numeric(15,2) NOT NULL DEFAULT 0,
  "paid_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "stock_reserved" boolean NOT NULL DEFAULT false,
  "customer_signature_path" character varying(255) NULL,
  "technician_signature_path" character varying(255) NULL,
  "sales_order_id" uuid NULL,
  "payment_term_id" uuid NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_service_order" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_service_order_customer_id" FOREIGN KEY ("tenant_id", "customer_id") REFERENCES "public"."partner" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_service_order_payment_term_id" FOREIGN KEY ("tenant_id", "payment_term_id") REFERENCES "public"."payment_term" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_service_order_sales_order_id" FOREIGN KEY ("tenant_id", "sales_order_id") REFERENCES "public"."sales_order" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_service_order_store_id" FOREIGN KEY ("tenant_id", "store_id") REFERENCES "public"."store" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_service_order_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_service_order_warehouse_id" FOREIGN KEY ("tenant_id", "warehouse_id") REFERENCES "public"."warehouse" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_service_order_approval_status" CHECK ((approval_status)::text = ANY (ARRAY[('pending'::character varying)::text, ('approved'::character varying)::text, ('rejected'::character varying)::text])),
  CONSTRAINT "ck_service_order_priority" CHECK ((priority)::text = ANY (ARRAY[('low'::character varying)::text, ('normal'::character varying)::text, ('high'::character varying)::text, ('urgent'::character varying)::text])),
  CONSTRAINT "ck_service_order_service_location" CHECK ((service_location)::text = ANY (ARRAY[('in_store'::character varying)::text, ('on_site'::character varying)::text, ('remote'::character varying)::text])),
  CONSTRAINT "ck_service_order_status" CHECK ((status)::text = ANY (ARRAY[('open'::character varying)::text, ('diagnosing'::character varying)::text, ('awaiting_approval'::character varying)::text, ('approved'::character varying)::text, ('in_progress'::character varying)::text, ('awaiting_parts'::character varying)::text, ('completed'::character varying)::text, ('delivered'::character varying)::text, ('cancelled'::character varying)::text]))
);
-- Create index "ix_service_order_customer_id" to table: "service_order"
CREATE INDEX "ix_service_order_customer_id" ON "public"."service_order" ("tenant_id", "customer_id");
-- Create index "ix_service_order_search_code" to table: "service_order"
CREATE INDEX "ix_service_order_search_code" ON "public"."service_order" USING GIN ((public.search_text((code)::text)) public.gin_trgm_ops);
-- Create index "ix_service_order_search_contact_name" to table: "service_order"
CREATE INDEX "ix_service_order_search_contact_name" ON "public"."service_order" USING GIN ((public.search_text((contact_name)::text)) public.gin_trgm_ops);
-- Create index "ix_service_order_search_reported_issue" to table: "service_order"
CREATE INDEX "ix_service_order_search_reported_issue" ON "public"."service_order" USING GIN ((public.search_text((reported_issue)::text)) public.gin_trgm_ops);
-- Create index "ix_service_order_status" to table: "service_order"
CREATE INDEX "ix_service_order_status" ON "public"."service_order" ("tenant_id", "status");
-- Create index "ix_service_order_technician_id_status" to table: "service_order"
CREATE INDEX "ix_service_order_technician_id_status" ON "public"."service_order" ("tenant_id", "technician_id", "status");
-- Create index "ix_service_order_tenant_id_payment_term_id" to table: "service_order"
CREATE INDEX "ix_service_order_tenant_id_payment_term_id" ON "public"."service_order" ("tenant_id", "payment_term_id");
-- Create index "ix_service_order_tenant_id_sales_order_id" to table: "service_order"
CREATE INDEX "ix_service_order_tenant_id_sales_order_id" ON "public"."service_order" ("tenant_id", "sales_order_id");
-- Create index "ix_service_order_tenant_id_store_id" to table: "service_order"
CREATE INDEX "ix_service_order_tenant_id_store_id" ON "public"."service_order" ("tenant_id", "store_id");
-- Create index "ix_service_order_tenant_id_warehouse_id" to table: "service_order"
CREATE INDEX "ix_service_order_tenant_id_warehouse_id" ON "public"."service_order" ("tenant_id", "warehouse_id");
-- Create index "uq_service_order_number" to table: "service_order"
CREATE UNIQUE INDEX "uq_service_order_number" ON "public"."service_order" ("tenant_id", "number");
-- Create "service_order_equipment" table
CREATE TABLE "public"."service_order_equipment" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "service_order_id" uuid NOT NULL,
  "equipment_type" character varying(100) NOT NULL,
  "brand" character varying(100) NULL,
  "model" character varying(100) NULL,
  "serial_number" character varying(100) NULL,
  "imei" character varying(20) NULL,
  "accessories" character varying(1000) NULL,
  "condition" character varying(1000) NULL,
  "password_hint" character varying(255) NULL,
  "notes" character varying(5000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_service_order_equipment" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_service_order_equipment_service_order_id" FOREIGN KEY ("tenant_id", "service_order_id") REFERENCES "public"."service_order" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_service_order_equipment_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_service_order_equipment_search_imei" to table: "service_order_equipment"
CREATE INDEX "ix_service_order_equipment_search_imei" ON "public"."service_order_equipment" USING GIN ((public.search_text((imei)::text)) public.gin_trgm_ops);
-- Create index "ix_service_order_equipment_search_model" to table: "service_order_equipment"
CREATE INDEX "ix_service_order_equipment_search_model" ON "public"."service_order_equipment" USING GIN ((public.search_text((model)::text)) public.gin_trgm_ops);
-- Create index "ix_service_order_equipment_search_serial_number" to table: "service_order_equipment"
CREATE INDEX "ix_service_order_equipment_search_serial_number" ON "public"."service_order_equipment" USING GIN ((public.search_text((serial_number)::text)) public.gin_trgm_ops);
-- Create index "ix_service_order_equipment_serial_number" to table: "service_order_equipment"
CREATE INDEX "ix_service_order_equipment_serial_number" ON "public"."service_order_equipment" ("tenant_id", "serial_number");
-- Create index "ix_service_order_equipment_service_order_id" to table: "service_order_equipment"
CREATE INDEX "ix_service_order_equipment_service_order_id" ON "public"."service_order_equipment" ("tenant_id", "service_order_id");
-- Create "service_order_item" table
CREATE TABLE "public"."service_order_item" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "service_order_id" uuid NOT NULL,
  "line" smallint NOT NULL,
  "kind" character varying(10) NOT NULL,
  "product_id" uuid NOT NULL,
  "description" character varying(255) NOT NULL,
  "quantity" numeric(15,4) NOT NULL,
  "unit_price" numeric(15,2) NOT NULL,
  "discount_amount" numeric(15,2) NOT NULL DEFAULT 0,
  "total" numeric(15,2) NOT NULL DEFAULT 0,
  "unit_cost" numeric(15,4) NOT NULL DEFAULT 0,
  "technician_id" uuid NULL,
  "stock_applied" boolean NOT NULL DEFAULT false,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_service_order_item" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_service_order_item_product_id" FOREIGN KEY ("tenant_id", "product_id") REFERENCES "public"."product" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_service_order_item_service_order_id" FOREIGN KEY ("tenant_id", "service_order_id") REFERENCES "public"."service_order" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_service_order_item_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_service_order_item_kind" CHECK ((kind)::text = ANY (ARRAY[('product'::character varying)::text, ('service'::character varying)::text]))
);
-- Create index "ix_service_order_item_service_order_id" to table: "service_order_item"
CREATE INDEX "ix_service_order_item_service_order_id" ON "public"."service_order_item" ("tenant_id", "service_order_id");
-- Create index "ix_service_order_item_tenant_id_product_id" to table: "service_order_item"
CREATE INDEX "ix_service_order_item_tenant_id_product_id" ON "public"."service_order_item" ("tenant_id", "product_id");
-- Create "service_order_status_history" table
CREATE TABLE "public"."service_order_status_history" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "created_at" timestamptz NOT NULL,
  "created_by" uuid NULL,
  "service_order_id" uuid NOT NULL,
  "from_status" character varying(20) NULL,
  "to_status" character varying(20) NOT NULL,
  "notes" character varying(1000) NULL,
  "changed_at" timestamptz NOT NULL,
  CONSTRAINT "pk_service_order_status_history" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_service_order_status_history_service_order_id" FOREIGN KEY ("tenant_id", "service_order_id") REFERENCES "public"."service_order" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_service_order_status_history_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_service_order_status_history_service_order_id" to table: "service_order_status_history"
CREATE INDEX "ix_service_order_status_history_service_order_id" ON "public"."service_order_status_history" ("tenant_id", "service_order_id", "changed_at");
-- Create "stock_balance" table
CREATE TABLE "public"."stock_balance" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "product_id" uuid NOT NULL,
  "warehouse_id" uuid NOT NULL,
  "quantity" numeric(15,4) NOT NULL DEFAULT 0,
  "reserved_quantity" numeric(15,4) NOT NULL DEFAULT 0,
  "average_cost" numeric(15,4) NOT NULL DEFAULT 0,
  "last_movement_at" timestamptz NULL,
  "updated_at" timestamptz NOT NULL,
  CONSTRAINT "pk_stock_balance" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_stock_balance_product_id" FOREIGN KEY ("tenant_id", "product_id") REFERENCES "public"."product" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_stock_balance_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_stock_balance_warehouse_id" FOREIGN KEY ("tenant_id", "warehouse_id") REFERENCES "public"."warehouse" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION
);
-- Create index "ix_stock_balance_warehouse_id" to table: "stock_balance"
CREATE INDEX "ix_stock_balance_warehouse_id" ON "public"."stock_balance" ("tenant_id", "warehouse_id");
-- Create index "uq_stock_balance_product_id_warehouse_id" to table: "stock_balance"
CREATE UNIQUE INDEX "uq_stock_balance_product_id_warehouse_id" ON "public"."stock_balance" ("tenant_id", "product_id", "warehouse_id");
-- Create "stock_movement" table
CREATE TABLE "public"."stock_movement" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "created_at" timestamptz NOT NULL,
  "created_by" uuid NULL,
  "product_id" uuid NOT NULL,
  "warehouse_id" uuid NOT NULL,
  "direction" character varying(3) NOT NULL,
  "reason" character varying(30) NOT NULL,
  "quantity" numeric(15,4) NOT NULL,
  "unit_cost" numeric(15,4) NOT NULL,
  "total_cost" numeric(15,2) NOT NULL,
  "balance_after" numeric(15,4) NOT NULL,
  "average_cost_after" numeric(15,4) NOT NULL,
  "source_type" character varying(30) NULL,
  "source_id" uuid NULL,
  "reversal_of" uuid NULL,
  "notes" text NULL,
  "occurred_at" timestamptz NOT NULL,
  CONSTRAINT "pk_stock_movement" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_stock_movement_product_id" FOREIGN KEY ("tenant_id", "product_id") REFERENCES "public"."product" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_stock_movement_reversal_of" FOREIGN KEY ("tenant_id", "reversal_of") REFERENCES "public"."stock_movement" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_stock_movement_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_stock_movement_warehouse_id" FOREIGN KEY ("tenant_id", "warehouse_id") REFERENCES "public"."warehouse" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_stock_movement_direction" CHECK ((direction)::text = ANY (ARRAY[('in'::character varying)::text, ('out'::character varying)::text])),
  CONSTRAINT "ck_stock_movement_reason" CHECK ((reason)::text = ANY (ARRAY[('initial'::character varying)::text, ('purchase'::character varying)::text, ('sale'::character varying)::text, ('sale_return'::character varying)::text, ('service_order'::character varying)::text, ('service_order_return'::character varying)::text, ('adjustment'::character varying)::text, ('transfer_in'::character varying)::text, ('transfer_out'::character varying)::text, ('inventory'::character varying)::text, ('loss'::character varying)::text, ('internal_use'::character varying)::text, ('reversal'::character varying)::text]))
);
-- Create index "ix_stock_movement_product_id_occurred_at" to table: "stock_movement"
CREATE INDEX "ix_stock_movement_product_id_occurred_at" ON "public"."stock_movement" ("tenant_id", "product_id", "occurred_at");
-- Create index "ix_stock_movement_reversal_of" to table: "stock_movement"
CREATE INDEX "ix_stock_movement_reversal_of" ON "public"."stock_movement" ("tenant_id", "reversal_of");
-- Create index "ix_stock_movement_source" to table: "stock_movement"
CREATE INDEX "ix_stock_movement_source" ON "public"."stock_movement" ("tenant_id", "source_type", "source_id");
-- Create index "ix_stock_movement_tenant_id_warehouse_id" to table: "stock_movement"
CREATE INDEX "ix_stock_movement_tenant_id_warehouse_id" ON "public"."stock_movement" ("tenant_id", "warehouse_id");
-- Create "stock_transfer" table
CREATE TABLE "public"."stock_transfer" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "number" bigint NOT NULL,
  "code" character varying(20) NOT NULL,
  "from_warehouse_id" uuid NOT NULL,
  "to_warehouse_id" uuid NOT NULL,
  "status" character varying(20) NOT NULL DEFAULT 'draft',
  "completed_at" timestamptz NULL,
  "notes" character varying(5000) NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_stock_transfer" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_stock_transfer_from_warehouse_id" FOREIGN KEY ("tenant_id", "from_warehouse_id") REFERENCES "public"."warehouse" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_stock_transfer_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_stock_transfer_to_warehouse_id" FOREIGN KEY ("tenant_id", "to_warehouse_id") REFERENCES "public"."warehouse" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "ck_stock_transfer_status" CHECK ((status)::text = ANY (ARRAY[('draft'::character varying)::text, ('completed'::character varying)::text, ('cancelled'::character varying)::text]))
);
-- Create index "ix_stock_transfer_tenant_id_from_warehouse_id" to table: "stock_transfer"
CREATE INDEX "ix_stock_transfer_tenant_id_from_warehouse_id" ON "public"."stock_transfer" ("tenant_id", "from_warehouse_id");
-- Create index "ix_stock_transfer_tenant_id_to_warehouse_id" to table: "stock_transfer"
CREATE INDEX "ix_stock_transfer_tenant_id_to_warehouse_id" ON "public"."stock_transfer" ("tenant_id", "to_warehouse_id");
-- Create index "uq_stock_transfer_number" to table: "stock_transfer"
CREATE UNIQUE INDEX "uq_stock_transfer_number" ON "public"."stock_transfer" ("tenant_id", "number");
-- Create "stock_transfer_item" table
CREATE TABLE "public"."stock_transfer_item" (
  "tenant_id" character varying(14) NOT NULL,
  "id" uuid NOT NULL,
  "transfer_id" uuid NOT NULL,
  "product_id" uuid NOT NULL,
  "quantity" numeric(15,4) NOT NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_stock_transfer_item" PRIMARY KEY ("tenant_id", "id"),
  CONSTRAINT "fk_stock_transfer_item_product_id" FOREIGN KEY ("tenant_id", "product_id") REFERENCES "public"."product" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_stock_transfer_item_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_stock_transfer_item_transfer_id" FOREIGN KEY ("tenant_id", "transfer_id") REFERENCES "public"."stock_transfer" ("tenant_id", "id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_stock_transfer_item_tenant_id_product_id" to table: "stock_transfer_item"
CREATE INDEX "ix_stock_transfer_item_tenant_id_product_id" ON "public"."stock_transfer_item" ("tenant_id", "product_id");
-- Create index "ix_stock_transfer_item_transfer_id" to table: "stock_transfer_item"
CREATE INDEX "ix_stock_transfer_item_transfer_id" ON "public"."stock_transfer_item" ("tenant_id", "transfer_id");
-- Create "user_company" table
CREATE TABLE "public"."user_company" (
  "membership_id" uuid NOT NULL,
  "user_id" uuid NOT NULL,
  "company_id" character varying(14) NOT NULL,
  "status" character varying(20) NOT NULL,
  "roles" text[] NOT NULL DEFAULT '{}',
  CONSTRAINT "pk_user_company" PRIMARY KEY ("membership_id"),
  CONSTRAINT "fk_user_company_company_id" FOREIGN KEY ("company_id") REFERENCES "public"."company" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION,
  CONSTRAINT "fk_user_company_user_id" FOREIGN KEY ("user_id") REFERENCES "public"."custom_user" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION
);
-- Create index "ix_user_company_company_id" to table: "user_company"
CREATE INDEX "ix_user_company_company_id" ON "public"."user_company" ("company_id");
-- Create index "uq_user_company_user_id_company_id" to table: "user_company"
CREATE UNIQUE INDEX "uq_user_company_user_id_company_id" ON "public"."user_company" ("user_id", "company_id");
