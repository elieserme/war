-- The tables of a company, created in its own schema (t_<cnpj>) at signup and migrated
-- at startup. They have no tenant_id: the schema is the company.

create table service_order (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    number bigint not null,
    code varchar(30) not null,
    status varchar(20) not null default 'open' constraint ck_service_order_status check (status in
        ('open', 'diagnosing', 'awaiting_approval', 'approved', 'in_progress', 'awaiting_parts', 'completed',
         'delivered', 'cancelled')),
    priority varchar(10) not null default 'normal'
        constraint ck_service_order_priority check (priority in ('low', 'normal', 'high', 'urgent')),
    customer_id uuid not null,
    contact_name varchar(255),
    contact_phone varchar(20),
    store_id uuid not null,
    warehouse_id uuid not null,
    technician_id uuid,
    attendant_id uuid,
    service_location varchar(10) not null default 'in_store'
        constraint ck_service_order_service_location check (service_location in ('in_store', 'on_site', 'remote')),
    service_address jsonb,
    opened_at timestamptz not null,
    promised_at timestamptz,
    started_at timestamptz,
    completed_at timestamptz,
    delivered_at timestamptz,
    cancelled_at timestamptz,
    cancel_reason varchar(1000),
    reported_issue varchar(5000) not null,
    diagnosis varchar(5000),
    solution varchar(5000),
    internal_notes varchar(5000),
    customer_notes varchar(5000),
    approval_status varchar(10)
        constraint ck_service_order_approval_status check (approval_status in ('pending', 'approved', 'rejected')),
    approved_at timestamptz,
    approved_by_name varchar(255),
    approval_channel varchar(20),
    warranty_days int not null default 90,
    warranty_until date,
    subtotal_products numeric(15, 2) not null default 0,
    subtotal_services numeric(15, 2) not null default 0,
    discount_amount numeric(15, 2) not null default 0,
    other_amount numeric(15, 2) not null default 0,
    total numeric(15, 2) not null default 0,
    paid_amount numeric(15, 2) not null default 0,
    stock_reserved boolean not null default false,
    customer_signature_path varchar(255),
    technician_signature_path varchar(255),
    sales_order_id uuid,
    payment_term_id uuid,
    constraint uq_service_order_number unique (number),
    constraint fk_service_order_customer_id foreign key (customer_id) references partner (id),
    constraint fk_service_order_store_id foreign key (store_id) references store (id),
    constraint fk_service_order_warehouse_id foreign key (warehouse_id) references warehouse (id),
    constraint fk_service_order_sales_order_id foreign key (sales_order_id) references sales_order (id),
    constraint fk_service_order_payment_term_id foreign key (payment_term_id)
        references payment_term (id)
);

create index ix_service_order_status on service_order (status);

create index ix_service_order_technician_id_status on service_order (technician_id, status);

create index ix_service_order_customer_id on service_order (customer_id);

create table service_order_equipment (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    service_order_id uuid not null,
    equipment_type varchar(100) not null,
    brand varchar(100),
    model varchar(100),
    serial_number varchar(100),
    imei varchar(20),
    accessories varchar(1000),
    condition varchar(1000),
    password_hint varchar(255),
    notes varchar(5000),
    constraint fk_service_order_equipment_service_order_id foreign key (service_order_id)
        references service_order (id) on delete cascade
);

create index ix_service_order_equipment_service_order_id on service_order_equipment (service_order_id);

create index ix_service_order_equipment_serial_number on service_order_equipment (serial_number);

create table service_order_item (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    service_order_id uuid not null,
    line smallint not null,
    kind varchar(10) not null constraint ck_service_order_item_kind check (kind in ('product', 'service')),
    product_id uuid not null,
    description varchar(255) not null,
    quantity numeric(15, 4) not null,
    unit_price numeric(15, 2) not null,
    discount_amount numeric(15, 2) not null default 0,
    total numeric(15, 2) not null default 0,
    unit_cost numeric(15, 4) not null default 0,
    technician_id uuid,
    stock_applied boolean not null default false,
    constraint fk_service_order_item_service_order_id foreign key (service_order_id)
        references service_order (id) on delete cascade,
    constraint fk_service_order_item_product_id foreign key (product_id) references product (id)
);

create index ix_service_order_item_service_order_id on service_order_item (service_order_id);

create table service_order_status_history (
    id uuid primary key,
    created_at timestamptz not null,
    created_by uuid,
    service_order_id uuid not null,
    from_status varchar(20),
    to_status varchar(20) not null,
    notes varchar(1000),
    changed_at timestamptz not null,
    constraint fk_service_order_status_history_service_order_id foreign key (service_order_id)
        references service_order (id) on delete cascade
);

create index ix_service_order_status_history_service_order_id on service_order_status_history (service_order_id, changed_at);
