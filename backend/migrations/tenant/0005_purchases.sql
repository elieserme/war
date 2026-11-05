-- The tables of a company, created in its own schema (t_<cnpj>) at signup and migrated
-- at startup. They have no tenant_id: the schema is the company.

create table purchase_order (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    number bigint not null,
    code varchar(30) not null,
    supplier_id uuid not null,
    store_id uuid not null,
    warehouse_id uuid not null,
    status varchar(20) not null default 'draft' constraint ck_purchase_order_status
        check (status in ('draft', 'sent', 'partially_received', 'received', 'cancelled')),
    issue_date date not null,
    expected_date date,
    payment_term_id uuid,
    subtotal numeric(15, 2) not null default 0,
    discount_amount numeric(15, 2) not null default 0,
    freight_amount numeric(15, 2) not null default 0,
    other_costs numeric(15, 2) not null default 0,
    total numeric(15, 2) not null default 0,
    notes varchar(5000),
    internal_notes varchar(5000),
    sent_at timestamptz,
    cancelled_at timestamptz,
    cancel_reason varchar(1000),
    constraint uq_purchase_order_number unique (number),
    constraint fk_purchase_order_supplier_id foreign key (supplier_id) references partner (id),
    constraint fk_purchase_order_store_id foreign key (store_id) references store (id),
    constraint fk_purchase_order_warehouse_id foreign key (warehouse_id) references warehouse (id),
    constraint fk_purchase_order_payment_term_id foreign key (payment_term_id) references payment_term (id)
);

create index ix_purchase_order_supplier_id on purchase_order (supplier_id);

create table purchase_order_item (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    purchase_order_id uuid not null,
    line smallint not null,
    product_id uuid not null,
    description varchar(255) not null,
    supplier_sku varchar(60),
    quantity numeric(15, 4) not null,
    received_quantity numeric(15, 4) not null default 0,
    unit_cost numeric(15, 4) not null,
    discount_amount numeric(15, 2) not null default 0,
    total numeric(15, 2) not null default 0,
    constraint fk_purchase_order_item_purchase_order_id foreign key (purchase_order_id)
        references purchase_order (id) on delete cascade,
    constraint fk_purchase_order_item_product_id foreign key (product_id) references product (id)
);

create index ix_purchase_order_item_purchase_order_id on purchase_order_item (purchase_order_id);

create table purchase_receipt (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    number bigint not null,
    code varchar(30) not null,
    purchase_order_id uuid,
    supplier_id uuid not null,
    warehouse_id uuid not null,
    status varchar(20) not null default 'draft'
        constraint ck_purchase_receipt_status check (status in ('draft', 'confirmed', 'cancelled')),
    invoice_number varchar(20),
    invoice_series varchar(5),
    invoice_key varchar(44),
    invoice_date date,
    received_at timestamptz,
    subtotal numeric(15, 2) not null default 0,
    discount_amount numeric(15, 2) not null default 0,
    freight_amount numeric(15, 2) not null default 0,
    other_costs numeric(15, 2) not null default 0,
    total numeric(15, 2) not null default 0,
    generate_payable boolean not null default true,
    payment_term_id uuid,
    financial_category_id uuid,
    notes varchar(5000),
    constraint uq_purchase_receipt_number unique (number),
    constraint fk_purchase_receipt_purchase_order_id foreign key (purchase_order_id)
        references purchase_order (id),
    constraint fk_purchase_receipt_supplier_id foreign key (supplier_id) references partner (id),
    constraint fk_purchase_receipt_warehouse_id foreign key (warehouse_id) references warehouse (id),
    constraint fk_purchase_receipt_payment_term_id foreign key (payment_term_id) references payment_term (id),
    constraint fk_purchase_receipt_financial_category_id foreign key (financial_category_id)
        references financial_category (id)
);

create index ix_purchase_receipt_purchase_order_id on purchase_receipt (purchase_order_id);

create unique index uq_purchase_receipt_invoice_key on purchase_receipt (invoice_key)
    where invoice_key is not null and status <> 'cancelled';

create table purchase_receipt_item (
    id uuid primary key,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    receipt_id uuid not null,
    purchase_order_item_id uuid,
    product_id uuid not null,
    description varchar(255) not null,
    quantity numeric(15, 4) not null,
    unit_cost numeric(15, 4) not null,
    discount_amount numeric(15, 2) not null default 0,
    apportioned_costs numeric(15, 2) not null default 0,
    total numeric(15, 2) not null default 0,
    update_sale_price boolean not null default false,
    new_sale_price numeric(15, 2),
    constraint fk_purchase_receipt_item_receipt_id foreign key (receipt_id)
        references purchase_receipt (id) on delete cascade,
    constraint fk_purchase_receipt_item_product_id foreign key (product_id) references product (id),
    constraint fk_purchase_receipt_item_purchase_order_item_id foreign key (purchase_order_item_id)
        references purchase_order_item (id)
);

create index ix_purchase_receipt_item_receipt_id on purchase_receipt_item (receipt_id);
