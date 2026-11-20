-- Modify "custom_user" table
ALTER TABLE "custom_user" ADD COLUMN "totp_secret" character varying(255) NULL, ADD COLUMN "totp_enabled_at" timestamptz NULL, ADD COLUMN "totp_last_step" bigint NOT NULL DEFAULT 0, ADD COLUMN "totp_recovery_codes" text[] NOT NULL DEFAULT '{}';
