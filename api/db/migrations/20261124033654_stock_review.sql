-- Create index "ix_sales_order_stock_review" to table: "sales_order"
CREATE INDEX "ix_sales_order_stock_review" ON "sales_order" ("tenant_id", "store_id") WHERE stock_review;
