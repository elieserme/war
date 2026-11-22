-- Modify "company" table
ALTER TABLE "company" ADD COLUMN "municipal_registration" character varying(50) NULL;
-- Create "acbr_token" table
CREATE TABLE "acbr_token" (
  "id" smallint NOT NULL DEFAULT 1,
  "access_token" text NOT NULL,
  "expires_at" timestamptz NOT NULL,
  "updated_at" timestamptz NOT NULL,
  CONSTRAINT "pk_acbr_token" PRIMARY KEY ("id"),
  CONSTRAINT "ck_acbr_token_single" CHECK (id = 1)
);
-- Create "fiscal_settings" table
CREATE TABLE "fiscal_settings" (
  "tenant_id" character varying(14) NOT NULL,
  "nfe_enabled" boolean NOT NULL DEFAULT false,
  "nfe_environment" character varying(20) NOT NULL DEFAULT 'homologacao',
  "nfe_series" smallint NOT NULL DEFAULT 1,
  "nfe_next_number_homologacao" integer NOT NULL DEFAULT 1,
  "nfe_next_number_producao" integer NOT NULL DEFAULT 1,
  "nfe_operation_nature" character varying(60) NOT NULL DEFAULT 'Venda de mercadoria',
  "nfe_cfop_internal" character varying(4) NOT NULL DEFAULT '5102',
  "nfe_cfop_interstate" character varying(4) NOT NULL DEFAULT '6102',
  "nfe_additional_info" character varying(2000) NULL,
  "nfse_enabled" boolean NOT NULL DEFAULT false,
  "nfse_environment" character varying(20) NOT NULL DEFAULT 'homologacao',
  "nfse_provider" character varying(100) NULL,
  "nfse_city_environments" character varying(20)[] NOT NULL DEFAULT '{}',
  "nfse_city_credentials" character varying(30)[] NOT NULL DEFAULT '{}',
  "nfse_national_code" character varying(6) NULL,
  "nfse_municipal_code" character varying(20) NULL,
  "nfse_iss_rate" numeric(5,2) NULL,
  "nfse_special_regime" smallint NOT NULL DEFAULT 0,
  "nfse_prefecture_sealed" text NULL,
  "certificate_subject" character varying(500) NULL,
  "certificate_cnpj" character varying(14) NULL,
  "certificate_issuer" character varying(500) NULL,
  "certificate_serial" character varying(100) NULL,
  "certificate_thumbprint" character varying(100) NULL,
  "certificate_valid_from" timestamptz NULL,
  "certificate_valid_until" timestamptz NULL,
  "certificate_uploaded_at" timestamptz NULL,
  "certificate_uploaded_by" uuid NULL,
  "certificate_warned_days" smallint NULL,
  "acbr_synced_at" timestamptz NULL,
  "created_at" timestamptz NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  "updated_by" uuid NULL,
  CONSTRAINT "pk_fiscal_settings" PRIMARY KEY ("tenant_id"),
  CONSTRAINT "fk_fiscal_settings_tenant_id" FOREIGN KEY ("tenant_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_fiscal_settings_nfe_environment" CHECK ((nfe_environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text])),
  CONSTRAINT "ck_fiscal_settings_nfse_environment" CHECK ((nfse_environment)::text = ANY (ARRAY[('homologacao'::character varying)::text, ('producao'::character varying)::text]))
);
-- The fiscal permissions (auth/catalog) for the roles of the companies that exist: admin
-- configures, manager reads; the owner passes every check already
UPDATE public.role SET permission_codes = array_cat(permission_codes, ARRAY['fiscal.read', 'fiscal.manage']::text[])
WHERE tenant_id IS NOT NULL AND is_system AND code = 'admin' AND NOT ('fiscal.manage' = ANY (permission_codes));
UPDATE public.role SET permission_codes = array_append(permission_codes, 'fiscal.read')
WHERE tenant_id IS NOT NULL AND is_system AND code = 'manager' AND NOT ('fiscal.read' = ANY (permission_codes));
