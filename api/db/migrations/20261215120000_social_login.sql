-- Modify "custom_user" table
ALTER TABLE "custom_user" ADD CONSTRAINT "ck_custom_user_social_login_disabled_by" CHECK ((social_login_disabled_by)::text = ANY ((ARRAY['owner'::character varying, 'platform'::character varying])::text[])), ADD COLUMN "social_login_disabled_at" timestamptz NULL, ADD COLUMN "social_login_disabled_by" character varying(20) NULL;
-- Create "user_identity" table
CREATE TABLE "user_identity" (
  "id" uuid NOT NULL,
  "user_id" uuid NOT NULL,
  "provider" character varying(20) NOT NULL,
  "subject" character varying(255) NOT NULL,
  "email" character varying(255) NULL,
  "created_at" timestamptz NOT NULL,
  "last_used_at" timestamptz NULL,
  CONSTRAINT "pk_user_identity" PRIMARY KEY ("id"),
  CONSTRAINT "fk_user_identity_user_id" FOREIGN KEY ("user_id") REFERENCES "custom_user" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "ck_user_identity_provider" CHECK ((provider)::text = ANY ((ARRAY['google'::character varying, 'apple'::character varying])::text[]))
);
-- Create index "uq_user_identity_provider_subject" to table: "user_identity"
CREATE UNIQUE INDEX "uq_user_identity_provider_subject" ON "user_identity" ("provider", "subject");
-- Create index "uq_user_identity_user_id_provider" to table: "user_identity"
CREATE UNIQUE INDEX "uq_user_identity_user_id_provider" ON "user_identity" ("user_id", "provider");
