ALTER TABLE stock_transfer_item ADD lots jsonb NOT NULL DEFAULT ('[]');

ALTER TABLE service_order_item ADD lots jsonb NOT NULL DEFAULT ('[]');

ALTER TABLE sales_order_item ADD lots jsonb NOT NULL DEFAULT ('[]');

ALTER TABLE purchase_receipt_item ADD lots jsonb NOT NULL DEFAULT ('[]');

ALTER TABLE product ADD tracking character varying(10) NOT NULL DEFAULT 'none';

CREATE TABLE stock_lot (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    product_id uuid NOT NULL,
    kind character varying(10) NOT NULL,
    code character varying(60) NOT NULL,
    expiration_date date,
    manufacturing_date date,
    created_at timestamp with time zone NOT NULL,
    created_by uuid,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_stock_lot PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_stock_lot_kind CHECK (kind in ('serial', 'lot')),
    CONSTRAINT fk_stock_lot_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES product (tenant_id, id),
    CONSTRAINT fk_stock_lot_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

CREATE TABLE stock_lot_balance (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    lot_id uuid NOT NULL,
    product_id uuid NOT NULL,
    warehouse_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_stock_lot_balance PRIMARY KEY (tenant_id, id),
    CONSTRAINT fk_stock_lot_balance_lot_id FOREIGN KEY (tenant_id, lot_id) REFERENCES stock_lot (tenant_id, id),
    CONSTRAINT fk_stock_lot_balance_product_id FOREIGN KEY (tenant_id, product_id) REFERENCES product (tenant_id, id),
    CONSTRAINT fk_stock_lot_balance_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE,
    CONSTRAINT fk_stock_lot_balance_warehouse_id FOREIGN KEY (tenant_id, warehouse_id) REFERENCES warehouse (tenant_id, id)
);

CREATE TABLE stock_movement_lot (
    tenant_id character varying(14) NOT NULL,
    id uuid NOT NULL,
    movement_id uuid NOT NULL,
    lot_id uuid NOT NULL,
    quantity numeric(15,4) NOT NULL,
    CONSTRAINT pk_stock_movement_lot PRIMARY KEY (tenant_id, id),
    CONSTRAINT ck_stock_movement_lot_quantity CHECK (quantity > 0),
    CONSTRAINT fk_stock_movement_lot_lot_id FOREIGN KEY (tenant_id, lot_id) REFERENCES stock_lot (tenant_id, id),
    CONSTRAINT fk_stock_movement_lot_movement_id FOREIGN KEY (tenant_id, movement_id) REFERENCES stock_movement (tenant_id, id),
    CONSTRAINT fk_stock_movement_lot_tenant_id FOREIGN KEY (tenant_id) REFERENCES company (id) ON DELETE CASCADE
);

ALTER TABLE product ADD CONSTRAINT ck_product_tracking CHECK (tracking in ('none', 'serial', 'lot'));

CREATE INDEX ix_stock_lot_code ON stock_lot (tenant_id, code);

CREATE INDEX ix_stock_lot_expiration_date ON stock_lot (tenant_id, expiration_date);

CREATE UNIQUE INDEX uq_stock_lot_product_id_code ON stock_lot (tenant_id, product_id, code);

CREATE INDEX ix_stock_lot_balance_product_id_warehouse_id ON stock_lot_balance (tenant_id, product_id, warehouse_id);

CREATE INDEX ix_stock_lot_balance_warehouse_id ON stock_lot_balance (tenant_id, warehouse_id);

CREATE UNIQUE INDEX uq_stock_lot_balance_lot_id_warehouse_id ON stock_lot_balance (tenant_id, lot_id, warehouse_id);

CREATE INDEX ix_stock_movement_lot_lot_id ON stock_movement_lot (tenant_id, lot_id);

CREATE INDEX ix_stock_movement_lot_movement_id ON stock_movement_lot (tenant_id, movement_id);
