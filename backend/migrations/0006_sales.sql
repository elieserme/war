-- Sales and cash sessions (03 §8): a sale reserves its stock when confirmed, and takes the
-- stock and the money when completed; the cash sales of an operator go to their session.

-- An operator's cash in a store: opened, moved by the cash sales, withdrawals and supplies,
-- and closed with the amount counted (04 §11.6)
create table cash_session (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    store_id uuid not null,
    financial_account_id uuid not null,
    operator_id uuid not null,
    status varchar(10) not null default 'open'
        constraint ck_cash_session_status check (status in ('open', 'closed')),
    opened_at timestamptz not null,
    opening_amount numeric(15, 2) not null default 0,
    closed_at timestamptz,
    closing_amount_declared numeric(15, 2),
    closing_amount_expected numeric(15, 2),
    -- declared - expected
    difference numeric(15, 2),
    -- Totals of the sales by payment method
    closing_summary jsonb,
    notes varchar(5000),
    constraint ak_cash_session_tenant_id_id unique (tenant_id, id),
    constraint fk_cash_session_store_id foreign key (tenant_id, store_id) references store (tenant_id, id),
    constraint fk_cash_session_financial_account_id foreign key (tenant_id, financial_account_id)
        references financial_account (tenant_id, id)
);
create index ix_cash_session_operator_id_status on cash_session (operator_id, status);
-- One open session per operator and store
create unique index uq_cash_session_open on cash_session (tenant_id, operator_id, store_id) where status = 'open';

alter table financial_transaction add constraint fk_financial_transaction_cash_session_id
    foreign key (tenant_id, cash_session_id) references cash_session (tenant_id, id);

-- draft, quote, confirmed (stock reserved), completed (stock out, money in) or
-- cancelled/expired (04 §11.3)
create table sales_order (
    id uuid primary key,
    tenant_id varchar(14) not null references company (id),
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    number bigint not null,
    code varchar(30) not null,
    channel varchar(10) not null default 'counter'
        constraint ck_sales_order_channel check (channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field')),
    status varchar(20) not null default 'draft' constraint ck_sales_order_status
        check (status in ('draft', 'quote', 'confirmed', 'completed', 'cancelled', 'expired')),
    customer_id uuid,
    customer_name varchar(255),
    customer_document varchar(14),
    store_id uuid not null,
    warehouse_id uuid not null,
    seller_id uuid,
    cash_session_id uuid,
    service_order_id uuid,
    issue_date date not null,
    valid_until date,
    delivery_date date,
    payment_term_id uuid,
    subtotal numeric(15, 2) not null default 0,
    discount_percent numeric(7, 4) not null default 0,
    general_discount_amount numeric(15, 2) not null default 0,
    discount_amount numeric(15, 2) not null default 0,
    freight_amount numeric(15, 2) not null default 0,
    other_amount numeric(15, 2) not null default 0,
    total numeric(15, 2) not null default 0,
    total_cost numeric(15, 2) not null default 0,
    paid_amount numeric(15, 2) not null default 0,
    change_amount numeric(15, 2) not null default 0,
    shipping_address jsonb,
    notes varchar(5000),
    internal_notes varchar(5000),
    approved_discount_by uuid,
    confirmed_at timestamptz,
    completed_at timestamptz,
    cancelled_at timestamptz,
    cancel_reason varchar(1000),
    constraint ak_sales_order_tenant_id_id unique (tenant_id, id),
    constraint uq_sales_order_tenant_id_number unique (tenant_id, number),
    constraint fk_sales_order_customer_id foreign key (tenant_id, customer_id) references partner (tenant_id, id),
    constraint fk_sales_order_store_id foreign key (tenant_id, store_id) references store (tenant_id, id),
    constraint fk_sales_order_warehouse_id foreign key (tenant_id, warehouse_id) references warehouse (tenant_id, id),
    constraint fk_sales_order_cash_session_id foreign key (tenant_id, cash_session_id) references cash_session (tenant_id, id),
    constraint fk_sales_order_payment_term_id foreign key (tenant_id, payment_term_id) references payment_term (tenant_id, id)
);
create index ix_sales_order_customer_id on sales_order (customer_id);
create index ix_sales_order_issue_date on sales_order (issue_date desc);
create index ix_sales_order_status on sales_order (status);
create index ix_sales_order_seller_id on sales_order (seller_id);
create index ix_sales_order_cash_session_id on sales_order (cash_session_id);

create table sales_order_item (
    id uuid primary key,
    tenant_id varchar(14) not null,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    sales_order_id uuid not null,
    line smallint not null,
    product_id uuid not null,
    description varchar(255) not null,
    unit_code varchar(10),
    quantity numeric(15, 4) not null,
    unit_price numeric(15, 2) not null,
    discount_percent numeric(7, 4) not null default 0,
    discount_amount numeric(15, 2) not null default 0,
    apportioned_discount numeric(15, 2) not null default 0,
    total numeric(15, 2) not null default 0,
    unit_cost numeric(15, 4) not null default 0,
    commission_percent numeric(7, 4) not null default 0,
    notes varchar(5000),
    constraint ak_sales_order_item_tenant_id_id unique (tenant_id, id),
    constraint fk_sales_order_item_sales_order_id foreign key (tenant_id, sales_order_id)
        references sales_order (tenant_id, id) on delete cascade,
    constraint fk_sales_order_item_product_id foreign key (tenant_id, product_id) references product (tenant_id, id)
);
create index ix_sales_order_item_sales_order_id on sales_order_item (sales_order_id);
create index ix_sales_order_item_product_id on sales_order_item (product_id);

create table sales_order_payment (
    id uuid primary key,
    tenant_id varchar(14) not null,
    created_at timestamptz,
    created_by uuid,
    updated_at timestamptz,
    updated_by uuid,
    sales_order_id uuid not null,
    payment_method_id uuid not null,
    amount numeric(15, 2) not null,
    installments smallint not null default 1,
    -- Cash handed over: the change is received_amount - amount
    received_amount numeric(15, 2),
    authorization_code varchar(60),
    card_brand varchar(30),
    pix_txid varchar(100),
    first_due_date date,
    notes varchar(1000),
    constraint ak_sales_order_payment_tenant_id_id unique (tenant_id, id),
    constraint fk_sales_order_payment_sales_order_id foreign key (tenant_id, sales_order_id)
        references sales_order (tenant_id, id) on delete cascade,
    constraint fk_sales_order_payment_payment_method_id foreign key (tenant_id, payment_method_id)
        references payment_method (tenant_id, id)
);
create index ix_sales_order_payment_sales_order_id on sales_order_payment (sales_order_id);
