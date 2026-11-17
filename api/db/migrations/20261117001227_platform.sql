-- Modify "company" table
ALTER TABLE "company" ADD COLUMN "blocked_reason" character varying(500) NULL, ADD COLUMN "blocked_at" timestamptz NULL;
-- Modify "custom_user" table
ALTER TABLE "custom_user" ADD COLUMN "blocked_at" timestamptz NULL, ADD COLUMN "blocked_reason" character varying(500) NULL;
-- Create "platform_account" table
CREATE TABLE "platform_account" (
  "id" uuid NOT NULL,
  "email" character varying(255) NOT NULL,
  "name" character varying(255) NOT NULL,
  "password_hash" character varying(255) NOT NULL,
  "role" character varying(20) NOT NULL,
  "partner_id" uuid NULL,
  "totp_secret" character varying(255) NULL,
  "totp_enabled_at" timestamptz NULL,
  "totp_last_step" bigint NOT NULL DEFAULT 0,
  "status" character varying(20) NOT NULL DEFAULT 'active',
  "failed_login_count" integer NOT NULL DEFAULT 0,
  "locked_until" timestamptz NULL,
  "last_login_at" timestamptz NULL,
  "created_at" timestamptz NOT NULL,
  "created_by" uuid NULL,
  "updated_at" timestamptz NULL,
  CONSTRAINT "pk_platform_account" PRIMARY KEY ("id"),
  CONSTRAINT "ck_platform_account_role" CHECK ((role)::text = ANY (ARRAY[('operator'::character varying)::text, ('partner'::character varying)::text])),
  CONSTRAINT "ck_platform_account_status" CHECK ((status)::text = ANY (ARRAY[('active'::character varying)::text, ('blocked'::character varying)::text]))
);
-- Create index "uq_platform_account_email" to table: "platform_account"
CREATE UNIQUE INDEX "uq_platform_account_email" ON "platform_account" ("email");
-- Create "platform_audit" table
CREATE TABLE "platform_audit" (
  "id" uuid NOT NULL,
  "account_id" uuid NULL,
  "action" character varying(100) NOT NULL,
  "target_type" character varying(50) NULL,
  "target_id" character varying(100) NULL,
  "data" jsonb NOT NULL DEFAULT '{}',
  "ip" character varying(45) NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_platform_audit" PRIMARY KEY ("id"),
  CONSTRAINT "fk_platform_audit_account_id" FOREIGN KEY ("account_id") REFERENCES "platform_account" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION
);
-- Create index "ix_platform_audit_account_id" to table: "platform_audit"
CREATE INDEX "ix_platform_audit_account_id" ON "platform_audit" ("account_id");
-- Create index "ix_platform_audit_created_at" to table: "platform_audit"
CREATE INDEX "ix_platform_audit_created_at" ON "platform_audit" ("created_at");
-- Create index "ix_platform_audit_target" to table: "platform_audit"
CREATE INDEX "ix_platform_audit_target" ON "platform_audit" ("target_type", "target_id");
-- Create "platform_session" table
CREATE TABLE "platform_session" (
  "id" uuid NOT NULL,
  "account_id" uuid NOT NULL,
  "family_id" uuid NOT NULL,
  "token_hash" character varying(64) NOT NULL,
  "expires_at" timestamptz NOT NULL,
  "revoked_at" timestamptz NULL,
  "user_agent" character varying(500) NULL,
  "ip" character varying(45) NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_platform_session" PRIMARY KEY ("id"),
  CONSTRAINT "fk_platform_session_account_id" FOREIGN KEY ("account_id") REFERENCES "platform_account" ("id") ON UPDATE NO ACTION ON DELETE NO ACTION
);
-- Create index "ix_platform_session_account_id" to table: "platform_session"
CREATE INDEX "ix_platform_session_account_id" ON "platform_session" ("account_id") WHERE (revoked_at IS NULL);
-- Create index "ix_platform_session_family_id" to table: "platform_session"
CREATE INDEX "ix_platform_session_family_id" ON "platform_session" ("family_id");
-- Create index "uq_platform_session_token_hash" to table: "platform_session"
CREATE UNIQUE INDEX "uq_platform_session_token_hash" ON "platform_session" ("token_hash");
