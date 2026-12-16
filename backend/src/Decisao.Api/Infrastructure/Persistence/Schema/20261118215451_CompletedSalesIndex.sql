CREATE INDEX ix_sales_order_completed_at ON sales_order (tenant_id, completed_at) WHERE status = 'completed';
