-- Create "contact_message" table
CREATE TABLE "contact_message" (
  "id" uuid NOT NULL,
  "number" bigint NOT NULL GENERATED ALWAYS AS IDENTITY,
  "name" character varying(255) NOT NULL,
  "email" character varying(255) NOT NULL,
  "phone" character varying(40) NULL,
  "subject" character varying(200) NOT NULL,
  "message" text NOT NULL,
  "locale" character varying(10) NOT NULL DEFAULT 'pt-br',
  "status" character varying(20) NOT NULL DEFAULT 'open',
  "ip" character varying(45) NULL,
  "last_activity_at" timestamptz NOT NULL,
  "replied_at" timestamptz NULL,
  "closed_at" timestamptz NULL,
  "closed_by" uuid NULL,
  "created_at" timestamptz NOT NULL,
  "updated_at" timestamptz NULL,
  CONSTRAINT "pk_contact_message" PRIMARY KEY ("id"),
  CONSTRAINT "fk_contact_message_closed_by" FOREIGN KEY ("closed_by") REFERENCES "platform_account" ("id") ON UPDATE NO ACTION ON DELETE SET NULL,
  CONSTRAINT "ck_contact_message_locale" CHECK ((locale)::text = ANY (ARRAY[('pt-br'::character varying)::text, ('en'::character varying)::text, ('es'::character varying)::text])),
  CONSTRAINT "ck_contact_message_status" CHECK ((status)::text = ANY (ARRAY[('open'::character varying)::text, ('replied'::character varying)::text, ('closed'::character varying)::text]))
);
-- Create index "ix_contact_message_created_at" to table: "contact_message"
CREATE INDEX "ix_contact_message_created_at" ON "contact_message" ("created_at");
-- Create index "ix_contact_message_status" to table: "contact_message"
CREATE INDEX "ix_contact_message_status" ON "contact_message" ("status", "last_activity_at");
-- Create index "uq_contact_message_number" to table: "contact_message"
CREATE UNIQUE INDEX "uq_contact_message_number" ON "contact_message" ("number");
-- Create "contact_reply" table
CREATE TABLE "contact_reply" (
  "id" uuid NOT NULL,
  "contact_id" uuid NOT NULL,
  "account_id" uuid NULL,
  "author_name" character varying(255) NOT NULL,
  "body" text NOT NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_contact_reply" PRIMARY KEY ("id"),
  CONSTRAINT "fk_contact_reply_account_id" FOREIGN KEY ("account_id") REFERENCES "platform_account" ("id") ON UPDATE NO ACTION ON DELETE SET NULL,
  CONSTRAINT "fk_contact_reply_contact_id" FOREIGN KEY ("contact_id") REFERENCES "contact_message" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_contact_reply_account_id" to table: "contact_reply"
CREATE INDEX "ix_contact_reply_account_id" ON "contact_reply" ("account_id");
-- Create index "ix_contact_reply_contact_id" to table: "contact_reply"
CREATE INDEX "ix_contact_reply_contact_id" ON "contact_reply" ("contact_id", "created_at");
