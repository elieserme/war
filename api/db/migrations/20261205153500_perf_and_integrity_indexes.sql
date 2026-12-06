-- Performance indexes for hot queries and unique reversal constraint
CREATE INDEX "ix_fiscal_event_created_at" ON "fiscal_event" ("tenant_id", "created_at");
CREATE INDEX "ix_audit_record_trash" ON "audit_record" ("tenant_id", "entity_type", "revision_id" DESC) WHERE ("rev_type" = 2);
CREATE INDEX "ix_cash_session_sync" ON "cash_session" ("tenant_id", "updated_at", "id");
CREATE INDEX "ix_financial_transaction_date" ON "financial_transaction" ("tenant_id", "transaction_date" DESC, "id" DESC);
CREATE INDEX "ix_sales_order_quote_valid_until" ON "sales_order" ("tenant_id", "valid_until") WHERE (("status")::text = 'quote'::text);
CREATE INDEX "ix_service_order_attendant_id" ON "service_order" ("tenant_id", "attendant_id");
CREATE UNIQUE INDEX "uq_stock_movement_reversal_of" ON "stock_movement" ("tenant_id", "reversal_of") WHERE ("reversal_of" IS NOT NULL);
