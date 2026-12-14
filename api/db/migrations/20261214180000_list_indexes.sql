-- The list of the stock movements is ordered by date, newest first: an index in that order, so a
-- page does not sort every movement of the company. And three indexes no query uses, on the
-- tables that get a row at every write: the reversal is found by the unique index
-- uq_stock_movement_reversal_of, the trash and the sync by their own partial indexes.
-- Create index "ix_stock_movement_occurred_at" to table: "stock_movement"
CREATE INDEX "ix_stock_movement_occurred_at" ON "stock_movement" ("tenant_id", "occurred_at" DESC, "id" DESC);
-- Drop index "ix_stock_movement_reversal_of" from table: "stock_movement"
DROP INDEX "ix_stock_movement_reversal_of";
-- Drop index "ix_audit_record_rev_type" from table: "audit_record"
DROP INDEX "ix_audit_record_rev_type";
-- Drop index "ix_audit_revision_user_id" from table: "audit_revision"
DROP INDEX "ix_audit_revision_user_id";
