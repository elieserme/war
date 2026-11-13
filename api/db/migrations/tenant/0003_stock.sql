-- The tables of a company, created in its own schema (t_<cnpj>) at signup and migrated
-- at startup. They have no tenant_id: the schema is the company.

create table stock_balance (
    id uuid primary key,
    product_id uuid not null,
    warehouse_id uuid not null,
    quantity numeric(15, 4) not null default 0,
    reserved_quantity numeric(15, 4) not null default 0,
    average_cost numeric(15, 4) not null default 0,
    last_movement_at timestamptz,
    updated_at timestamptz not null,
    constraint uq_stock_balance_product_id_warehouse_id unique (product_id, warehouse_id),
    constraint fk_stock_balance_product_id foreign key (product_id) references product (id),
    constraint fk_stock_balance_warehouse_id foreign key (warehouse_id) references warehouse (id)
);

create index ix_stock_balance_warehouse_id on stock_balance (warehouse_id);

create table stock_movement (
    id uuid primary key,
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
    source_type varchar(30),
    source_id uuid,
    reversal_of uuid,
    notes text,
    occurred_at timestamptz not null,
    constraint fk_stock_movement_product_id foreign key (product_id) references product (id),
    constraint fk_stock_movement_warehouse_id foreign key (warehouse_id) references warehouse (id),
    constraint fk_stock_movement_reversal_of foreign key (reversal_of) references stock_movement (id)
);

create index ix_stock_movement_product_id_occurred_at on stock_movement (product_id, occurred_at);

create index ix_stock_movement_source on stock_movement (source_type, source_id);

create index ix_stock_movement_reversal_of on stock_movement (reversal_of);

create table stock_transfer (
    id uuid primary key,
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
    constraint uq_stock_transfer_number unique (number),
    constraint fk_stock_transfer_from_warehouse_id foreign key (from_warehouse_id) references warehouse (id),
    constraint fk_stock_transfer_to_warehouse_id foreign key (to_warehouse_id) references warehouse (id)
);

create table stock_transfer_item (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    transfer_id uuid not null,
    product_id uuid not null,
    quantity numeric(15, 4) not null,
    constraint fk_stock_transfer_item_transfer_id foreign key (transfer_id) references stock_transfer (id) on delete cascade,
    constraint fk_stock_transfer_item_product_id foreign key (product_id) references product (id)
);

create index ix_stock_transfer_item_transfer_id on stock_transfer_item (transfer_id);

create table inventory_count (
    id uuid primary key,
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
    constraint uq_inventory_count_number unique (number),
    constraint fk_inventory_count_warehouse_id foreign key (warehouse_id) references warehouse (id),
    constraint fk_inventory_count_category_id foreign key (category_id) references product_category (id)
);

create table inventory_count_item (
    id uuid primary key,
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
    constraint uq_inventory_count_item_count_product unique (inventory_count_id, product_id),
    constraint fk_inventory_count_item_inventory_count_id foreign key (inventory_count_id)
        references inventory_count (id) on delete cascade,
    constraint fk_inventory_count_item_product_id foreign key (product_id) references product (id)
);

create index ix_inventory_count_item_inventory_count_id on inventory_count_item (inventory_count_id);
