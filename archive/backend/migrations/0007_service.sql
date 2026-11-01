-- Service orders (03 §9): open, diagnosed, approved by the customer, worked on, completed
-- (parts out of the stock) and delivered (money in), or cancelled (04 §11.4).

create table service_order (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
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
    -- The parts are reserved while the work is on (in_progress, awaiting_parts)
    stock_reserved boolean not null default false,
    customer_signature_path varchar(255),
    technician_signature_path varchar(255),
    -- When invoiced as a sale (not made by the API yet)
    sales_order_id uuid,
    payment_term_id uuid,
    constraint ak_service_order_tenant_id_id unique (tenant_id, id),
    constraint uq_service_order_tenant_id_number unique (tenant_id, number),
    constraint fk_service_order_customer_id foreign key (tenant_id, customer_id) references partner (tenant_id, id),
    constraint fk_service_order_store_id foreign key (tenant_id, store_id) references store (tenant_id, id),
    constraint fk_service_order_warehouse_id foreign key (tenant_id, warehouse_id) references warehouse (tenant_id, id),
    constraint fk_service_order_sales_order_id foreign key (tenant_id, sales_order_id) references sales_order (tenant_id, id),
    constraint fk_service_order_payment_term_id foreign key (tenant_id, payment_term_id)
        references payment_term (tenant_id, id)
);
create index ix_service_order_status on service_order (status);
create index ix_service_order_technician_id_status on service_order (technician_id, status);
create index ix_service_order_customer_id on service_order (customer_id);

-- An equipment left for the service
create table service_order_equipment (
    id uuid primary key,
    tenant_id varchar(14) not null,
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
    -- Unlock password or pattern: shown only to the technician (and view_all)
    password_hint varchar(255),
    notes varchar(5000),
    constraint ak_service_order_equipment_tenant_id_id unique (tenant_id, id),
    constraint fk_service_order_equipment_service_order_id foreign key (tenant_id, service_order_id)
        references service_order (tenant_id, id) on delete cascade
);
create index ix_service_order_equipment_service_order_id on service_order_equipment (service_order_id);
create index ix_service_order_equipment_serial_number on service_order_equipment (serial_number);

-- A part (product) or a service of the order; services are products of kind service
create table service_order_item (
    id uuid primary key,
    tenant_id varchar(14) not null,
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
    -- The part already left the stock (on completion)
    stock_applied boolean not null default false,
    constraint ak_service_order_item_tenant_id_id unique (tenant_id, id),
    constraint fk_service_order_item_service_order_id foreign key (tenant_id, service_order_id)
        references service_order (tenant_id, id) on delete cascade,
    constraint fk_service_order_item_product_id foreign key (tenant_id, product_id) references product (tenant_id, id)
);
create index ix_service_order_item_service_order_id on service_order_item (service_order_id);

-- A change of status, immutable; not audited, as it is the history
create table service_order_status_history (
    id uuid primary key,
    tenant_id varchar(14) not null,
    created_at timestamptz not null,
    created_by uuid,
    service_order_id uuid not null,
    from_status varchar(20),
    to_status varchar(20) not null,
    notes varchar(1000),
    changed_at timestamptz not null,
    constraint fk_service_order_status_history_service_order_id foreign key (tenant_id, service_order_id)
        references service_order (tenant_id, id) on delete cascade
);
create index ix_service_order_status_history_service_order_id on service_order_status_history (service_order_id, changed_at);
