CREATE INDEX ix_stock_movement_occurred_at ON stock_movement (tenant_id, occurred_at DESC, id DESC);

CREATE INDEX ix_service_order_attendant_id ON service_order (tenant_id, attendant_id);

CREATE INDEX ix_sales_order_quote_valid_until ON sales_order (tenant_id, valid_until) WHERE status = 'quote';

CREATE INDEX ix_financial_transaction_date ON financial_transaction (tenant_id, transaction_date DESC, id DESC);

CREATE INDEX ix_cash_session_sync ON cash_session (tenant_id, updated_at, id);

CREATE INDEX ix_audit_record_trash ON audit_record (tenant_id, entity_type, revision_id DESC) WHERE rev_type = 2;
