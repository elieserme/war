-- Purchases (03 §7): orders to suppliers and the receipts of goods, of an order or on
-- their own; a confirmed receipt moves the stock and makes the payable.

-- draft -> sent -> partially_received/received (by the confirmed receipts), or cancelled
create table purchase_order (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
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
    constraint ak_purchase_order_tenant_id_id unique (tenant_id, id),
    constraint uq_purchase_order_tenant_id_number unique (tenant_id, number),
    constraint fk_purchase_order_supplier_id foreign key (tenant_id, supplier_id) references partner (tenant_id, id),
    constraint fk_purchase_order_store_id foreign key (tenant_id, store_id) references store (tenant_id, id),
    constraint fk_purchase_order_warehouse_id foreign key (tenant_id, warehouse_id) references warehouse (tenant_id, id),
    constraint fk_purchase_order_payment_term_id foreign key (tenant_id, payment_term_id) references payment_term (tenant_id, id)
);
create index ix_purchase_order_supplier_id on purchase_order (supplier_id);

create table purchase_order_item (
    id uuid primary key,
    tenant_id varchar(14) not null,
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
    constraint ak_purchase_order_item_tenant_id_id unique (tenant_id, id),
    constraint fk_purchase_order_item_purchase_order_id foreign key (tenant_id, purchase_order_id)
        references purchase_order (tenant_id, id) on delete cascade,
    constraint fk_purchase_order_item_product_id foreign key (tenant_id, product_id) references product (tenant_id, id)
);
create index ix_purchase_order_item_purchase_order_id on purchase_order_item (purchase_order_id);

-- draft, then confirmed (stock, costs, the order and the payable) or cancelled (reverses them)
create table purchase_receipt (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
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
    constraint ak_purchase_receipt_tenant_id_id unique (tenant_id, id),
    constraint uq_purchase_receipt_tenant_id_number unique (tenant_id, number),
    constraint fk_purchase_receipt_purchase_order_id foreign key (tenant_id, purchase_order_id)
        references purchase_order (tenant_id, id),
    constraint fk_purchase_receipt_supplier_id foreign key (tenant_id, supplier_id) references partner (tenant_id, id),
    constraint fk_purchase_receipt_warehouse_id foreign key (tenant_id, warehouse_id) references warehouse (tenant_id, id),
    constraint fk_purchase_receipt_payment_term_id foreign key (tenant_id, payment_term_id) references payment_term (tenant_id, id),
    constraint fk_purchase_receipt_financial_category_id foreign key (tenant_id, financial_category_id)
        references financial_category (tenant_id, id)
);
create index ix_purchase_receipt_purchase_order_id on purchase_receipt (purchase_order_id);
-- An invoice is received once, unless its receipt was cancelled
create unique index uq_purchase_receipt_tenant_id_invoice_key on purchase_receipt (tenant_id, invoice_key)
    where invoice_key is not null and status <> 'cancelled';

create table purchase_receipt_item (
    id uuid primary key,
    tenant_id varchar(14) not null,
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
    constraint ak_purchase_receipt_item_tenant_id_id unique (tenant_id, id),
    constraint fk_purchase_receipt_item_receipt_id foreign key (tenant_id, receipt_id)
        references purchase_receipt (tenant_id, id) on delete cascade,
    constraint fk_purchase_receipt_item_product_id foreign key (tenant_id, product_id) references product (tenant_id, id),
    constraint fk_purchase_receipt_item_purchase_order_item_id foreign key (tenant_id, purchase_order_item_id)
        references purchase_order_item (tenant_id, id)
);
create index ix_purchase_receipt_item_receipt_id on purchase_receipt_item (receipt_id);
