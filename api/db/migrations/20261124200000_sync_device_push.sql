-- Modify "sync_device" table
ALTER TABLE "sync_device" ADD COLUMN "pushed_at" timestamptz NULL;
