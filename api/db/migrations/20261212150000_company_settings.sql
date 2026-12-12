-- Modify "company" table
ALTER TABLE "company" ADD COLUMN "settings" jsonb NOT NULL DEFAULT '{}';
