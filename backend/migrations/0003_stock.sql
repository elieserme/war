-- The stock (03 §6): the balance of each product in each warehouse, its immutable
-- movements, transfers between warehouses and inventory counts. Balances and movements
-- are kept by the stock service only, without history (the movements are the history).

create table stock_balance (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    product_id uuid not null,
    warehouse_id uuid not null,
    quantity numeric(15, 4) not null default 0,
    reserved_quantity numeric(15, 4) not null default 0,
    average_cost numeric(15, 4) not null default 0,
    last_movement_at timestamptz,
    updated_at timestamptz not null,
    constraint ak_stock_balance_tenant_id_id unique (tenant_id, id),
    constraint uq_stock_balance_tenant_id_product_id_warehouse_id unique (tenant_id, product_id, warehouse_id),
    constraint fk_stock_balance_product_id foreign key (tenant_id, product_id) references product (tenant_id, id),
    constraint fk_stock_balance_warehouse_id foreign key (tenant_id, warehouse_id) references warehouse (tenant_id, id)
);
create index ix_stock_balance_warehouse_id on stock_balance (warehouse_id);

create table stock_movement (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz not null,
    created_by uuid,
    product_id uuid not null,
    warehouse_id uuid not null,
    direction varchar(3) not null constraint ck_stock_movement_direction check (direction in ('in', 'out')),
    reason varchar(30) not null constraint ck_stock_movement_reason check (reason in (
        'initial', 'purchase', 'sale', 'sale_return', 'service_order', 'service_order_return', 'adjustment',
        'transfer_in', 'transfer_out', 'inventory', 'loss', 'internal_use', 'reversal')),
    quantity numeric(15, 4) not null,
    unit_cost numeric(15, 4) not null,
    total_cost numeric(15, 2) not null,
    balance_after numeric(15, 4) not null,
    average_cost_after numeric(15, 4) not null,
    -- sales_order, purchase_receipt, service_order, stock_transfer, inventory_count or manual
    source_type varchar(30),
    source_id uuid,
    reversal_of uuid,
    notes text,
    occurred_at timestamptz not null,
    constraint ak_stock_movement_tenant_id_id unique (tenant_id, id),
    constraint fk_stock_movement_product_id foreign key (tenant_id, product_id) references product (tenant_id, id),
    constraint fk_stock_movement_warehouse_id foreign key (tenant_id, warehouse_id) references warehouse (tenant_id, id),
    constraint fk_stock_movement_reversal_of foreign key (tenant_id, reversal_of) references stock_movement (tenant_id, id)
);
create index ix_stock_movement_product_id_occurred_at on stock_movement (product_id, occurred_at);
create index ix_stock_movement_source on stock_movement (source_type, source_id);
create index ix_stock_movement_reversal_of on stock_movement (reversal_of);

-- draft, then completed (moves the stock) or cancelled
create table stock_transfer (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    number bigint not null,
    code varchar(20) not null,
    from_warehouse_id uuid not null,
    to_warehouse_id uuid not null,
    status varchar(20) not null default 'draft'
        constraint ck_stock_transfer_status check (status in ('draft', 'completed', 'cancelled')),
    completed_at timestamptz,
    notes varchar(5000),
    constraint ak_stock_transfer_tenant_id_id unique (tenant_id, id),
    constraint uq_stock_transfer_tenant_id_number unique (tenant_id, number),
    constraint fk_stock_transfer_from_warehouse_id foreign key (tenant_id, from_warehouse_id) references warehouse (tenant_id, id),
    constraint fk_stock_transfer_to_warehouse_id foreign key (tenant_id, to_warehouse_id) references warehouse (tenant_id, id)
);

create table stock_transfer_item (
    id uuid primary key,
    tenant_id varchar(14) not null,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    transfer_id uuid not null,
    product_id uuid not null,
    quantity numeric(15, 4) not null,
    constraint ak_stock_transfer_item_tenant_id_id unique (tenant_id, id),
    constraint fk_stock_transfer_item_transfer_id foreign key (tenant_id, transfer_id) references stock_transfer (tenant_id, id) on delete cascade,
    constraint fk_stock_transfer_item_product_id foreign key (tenant_id, product_id) references product (tenant_id, id)
);
create index ix_stock_transfer_item_transfer_id on stock_transfer_item (transfer_id);

-- open, counting (after the snapshot of the balances), then closed or cancelled
create table inventory_count (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    number bigint not null,
    code varchar(20) not null,
    warehouse_id uuid not null,
    scope varchar(20) not null default 'full' constraint ck_inventory_count_scope check (scope in ('full', 'category', 'selected')),
    category_id uuid,
    status varchar(20) not null default 'open'
        constraint ck_inventory_count_status check (status in ('open', 'counting', 'closed', 'cancelled')),
    started_at timestamptz,
    closed_at timestamptz,
    notes varchar(5000),
    constraint ak_inventory_count_tenant_id_id unique (tenant_id, id),
    constraint uq_inventory_count_tenant_id_number unique (tenant_id, number),
    constraint fk_inventory_count_warehouse_id foreign key (tenant_id, warehouse_id) references warehouse (tenant_id, id),
    constraint fk_inventory_count_category_id foreign key (tenant_id, category_id) references product_category (tenant_id, id)
);

create table inventory_count_item (
    id uuid primary key,
    tenant_id varchar(14) not null,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    inventory_count_id uuid not null,
    product_id uuid not null,
    expected_quantity numeric(15, 4),
    counted_quantity numeric(15, 4),
    counted_by uuid,
    counted_at timestamptz,
    constraint ak_inventory_count_item_tenant_id_id unique (tenant_id, id),
    constraint uq_inventory_count_item_tenant_id_count_product unique (tenant_id, inventory_count_id, product_id),
    constraint fk_inventory_count_item_inventory_count_id foreign key (tenant_id, inventory_count_id)
        references inventory_count (tenant_id, id) on delete cascade,
    constraint fk_inventory_count_item_product_id foreign key (tenant_id, product_id) references product (tenant_id, id)
);
create index ix_inventory_count_item_inventory_count_id on inventory_count_item (inventory_count_id);
