DROP INDEX ix_sales_order_tenant_id_store_id;

ALTER TABLE sales_order DROP CONSTRAINT ck_sales_order_channel;

ALTER TABLE sales_order ADD late_entry boolean NOT NULL DEFAULT FALSE;

ALTER TABLE sales_order ADD offline_at timestamp with time zone;

ALTER TABLE sales_order ADD stock_review boolean NOT NULL DEFAULT FALSE;

ALTER TABLE cash_session ADD late_cash numeric(15,2) NOT NULL DEFAULT 0.0;

CREATE TABLE sync_device (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    number integer NOT NULL,
    platform character varying(10) NOT NULL,
    name character varying(100),
    app_version character varying(30),
    push_token character varying(255),
    pending integer NOT NULL DEFAULT 0,
    last_seen_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone,
    pushed_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_sync_device PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_sync_device_pending CHECK (pending >= 0),
    CONSTRAINT ck_sync_device_platform CHECK (platform in ('ios', 'android', 'windows')),
    CONSTRAINT fk_sync_device_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_sync_device_user_id FOREIGN KEY (user_id) REFERENCES custom_user (id)
);

CREATE INDEX ix_stock_balance_sync ON stock_balance (tenant_id, updated_at, id);

CREATE INDEX ix_service_order_sync ON service_order (tenant_id, updated_at, id);

CREATE INDEX ix_sales_order_stock_review ON sales_order (tenant_id, store_id) WHERE stock_review;

CREATE INDEX ix_sales_order_sync ON sales_order (tenant_id, updated_at, id);

ALTER TABLE sales_order ADD CONSTRAINT ck_sales_order_channel CHECK (channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field', 'desktop'));

CREATE INDEX ix_product_sync ON product (tenant_id, updated_at, id);

CREATE INDEX ix_partner_sync ON partner (tenant_id, updated_at, id);

CREATE INDEX ix_audit_record_sync_delete ON audit_record (tenant_id, revision_id) WHERE rev_type = 2;

CREATE INDEX ix_sync_device_user_id ON sync_device (tenant_id, user_id);

CREATE INDEX ix_sync_device_user_id1 ON sync_device (user_id);

CREATE UNIQUE INDEX uq_sync_device_number ON sync_device (tenant_id, number);
