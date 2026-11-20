-- Create "support_ticket" table
CREATE TABLE "support_ticket" (
  "id" uuid NOT NULL,
  "number" bigint NOT NULL GENERATED ALWAYS AS IDENTITY,
  "company_id" character varying(14) NOT NULL,
  "user_id" uuid NULL,
  "subject" character varying(200) NOT NULL,
  "category" character varying(20) NOT NULL,
  "status" character varying(20) NOT NULL,
  "opened_by" character varying(10) NOT NULL,
  "account_id" uuid NULL,
  "last_message_at" timestamptz NOT NULL,
  "closed_at" timestamptz NULL,
  "closed_by" uuid NULL,
  "created_at" timestamptz NOT NULL,
  "updated_at" timestamptz NULL,
  CONSTRAINT "pk_support_ticket" PRIMARY KEY ("id"),
  CONSTRAINT "fk_support_ticket_account_id" FOREIGN KEY ("account_id") REFERENCES "platform_account" ("id") ON UPDATE NO ACTION ON DELETE SET NULL,
  CONSTRAINT "fk_support_ticket_closed_by" FOREIGN KEY ("closed_by") REFERENCES "platform_account" ("id") ON UPDATE NO ACTION ON DELETE SET NULL,
  CONSTRAINT "fk_support_ticket_company_id" FOREIGN KEY ("company_id") REFERENCES "company" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_support_ticket_user_id" FOREIGN KEY ("user_id") REFERENCES "custom_user" ("id") ON UPDATE NO ACTION ON DELETE SET NULL,
  CONSTRAINT "ck_support_ticket_category" CHECK ((category)::text = ANY (ARRAY[('question'::character varying)::text, ('problem'::character varying)::text, ('billing'::character varying)::text, ('suggestion'::character varying)::text])),
  CONSTRAINT "ck_support_ticket_opened_by" CHECK ((opened_by)::text = ANY (ARRAY[('user'::character varying)::text, ('operator'::character varying)::text])),
  CONSTRAINT "ck_support_ticket_status" CHECK ((status)::text = ANY (ARRAY[('waiting_support'::character varying)::text, ('waiting_user'::character varying)::text, ('closed'::character varying)::text]))
);
-- Create index "ix_support_ticket_company_id" to table: "support_ticket"
CREATE INDEX "ix_support_ticket_company_id" ON "support_ticket" ("company_id", "last_message_at");
-- Create index "ix_support_ticket_status" to table: "support_ticket"
CREATE INDEX "ix_support_ticket_status" ON "support_ticket" ("status", "last_message_at");
-- Create index "ix_support_ticket_user_id" to table: "support_ticket"
CREATE INDEX "ix_support_ticket_user_id" ON "support_ticket" ("user_id");
-- Create index "uq_support_ticket_number" to table: "support_ticket"
CREATE UNIQUE INDEX "uq_support_ticket_number" ON "support_ticket" ("number");
-- Create "support_message" table
CREATE TABLE "support_message" (
  "id" uuid NOT NULL,
  "ticket_id" uuid NOT NULL,
  "author" character varying(10) NOT NULL,
  "user_id" uuid NULL,
  "account_id" uuid NULL,
  "author_name" character varying(255) NOT NULL,
  "body" text NOT NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_support_message" PRIMARY KEY ("id"),
  CONSTRAINT "fk_support_message_account_id" FOREIGN KEY ("account_id") REFERENCES "platform_account" ("id") ON UPDATE NO ACTION ON DELETE SET NULL,
  CONSTRAINT "fk_support_message_ticket_id" FOREIGN KEY ("ticket_id") REFERENCES "support_ticket" ("id") ON UPDATE NO ACTION ON DELETE CASCADE,
  CONSTRAINT "fk_support_message_user_id" FOREIGN KEY ("user_id") REFERENCES "custom_user" ("id") ON UPDATE NO ACTION ON DELETE SET NULL,
  CONSTRAINT "ck_support_message_author" CHECK ((author)::text = ANY (ARRAY[('user'::character varying)::text, ('operator'::character varying)::text]))
);
-- Create index "ix_support_message_account_id" to table: "support_message"
CREATE INDEX "ix_support_message_account_id" ON "support_message" ("account_id");
-- Create index "ix_support_message_ticket_id" to table: "support_message"
CREATE INDEX "ix_support_message_ticket_id" ON "support_message" ("ticket_id", "created_at");
-- Create index "ix_support_message_user_id" to table: "support_message"
CREATE INDEX "ix_support_message_user_id" ON "support_message" ("user_id");
-- Create "support_attachment" table
CREATE TABLE "support_attachment" (
  "id" uuid NOT NULL,
  "message_id" uuid NOT NULL,
  "file_name" character varying(255) NOT NULL,
  "content_type" character varying(100) NOT NULL,
  "size_bytes" integer NOT NULL,
  "storage_key" character varying(500) NOT NULL,
  "created_at" timestamptz NOT NULL,
  CONSTRAINT "pk_support_attachment" PRIMARY KEY ("id"),
  CONSTRAINT "fk_support_attachment_message_id" FOREIGN KEY ("message_id") REFERENCES "support_message" ("id") ON UPDATE NO ACTION ON DELETE CASCADE
);
-- Create index "ix_support_attachment_message_id" to table: "support_attachment"
CREATE INDEX "ix_support_attachment_message_id" ON "support_attachment" ("message_id");
